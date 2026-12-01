const test = require('node:test');
const assert = require('node:assert/strict');
const { client, decide, reconcile, repository, optIn } = require('./maintenance-review-loop.cjs');
const head = 'a'.repeat(40);
const reviewer = 'copilot-pull-request-reviewer[bot]';
const implementer = 'copilot-swe-agent[bot]';

function fixture() {
  return { pr: { id: 123, state: 'open', merged: false, changed_files: 13, body: optIn,
    user: { login: implementer }, base: { ref: 'master', repo: { full_name: repository } },
    head: { sha: head, ref: 'copilot/test-upgrade', repo: { full_name: repository } } },
  actor: 'maintainer', permission: 'write', tasks: [], comments: [], runs: [],
  checks: ['validate-harness', 'build-retained-applications'].map((name, index) =>
    ({ name, id: index + 1, status: 'completed', conclusion: 'success' })),
  reviews: [{ id: 1, user: { login: reviewer }, commit_id: head, state: 'COMMENTED' }],
  threads: [{ isResolved: false, comments: { nodes: [
    { author: { login: 'copilot-pull-request-reviewer' }, body: 'Check the exception comparison', url: 'https://github.com/example/finding' }
  ] } }] };
}

test('requests one scoped same-PR repair with evidence, checks, metadata and disposition instructions', () => {
  const result = decide(fixture());
  assert.equal(result.state, 'REPAIR');
  assert.equal(result.cycle, 1);
  for (const text of ['@copilot', 'SAME PR', head, 'ORIGINAL', '-Build', 'sample-planner',
    'short title', 'maintenance-disposition:CURRENT_HEAD_SHA', 'Do not create another PR']) {
    assert.ok(result.body.includes(text), text);
  }
});

test('counts trusted durable attempts across heads and stops after three', () => {
  const data = fixture();
  for (let cycle = 1; cycle <= 3; cycle++) {
    assert.equal(decide(data).cycle, cycle);
    data.comments.push({ user: { login: data.actor },
      body: `<!-- maintenance-repair:v1 head=${String(cycle).repeat(40)} cycle=${cycle} -->` });
  }
  assert.equal(decide(data).state, 'BLOCKED');
});

test('duplicate events wait for agent start, then block an unfulfilled completed same-head repair', () => {
  const data = fixture();
  data.comments.push({ user: { login: data.actor }, body: decide(data).body, created_at: '2026-11-30T01:00:00Z' });
  assert.equal(decide(data).state, 'WAIT');
  data.tasks.push({ state: 'completed', created_at: '2026-11-30T01:00:01Z',
    artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
  assert.equal(decide(data).state, 'BLOCKED');
});

test('untrusted markers and dispositions do not influence state', () => {
  const data = fixture();
  data.comments.push({ user: { login: 'outsider' }, body: decide(data).body });
  data.threads[0].comments.nodes.push({ author: { login: 'outsider' }, body: `<!-- maintenance-disposition:${head} -->` });
  assert.equal(decide(data).cycle, 1);
});

test('completed checks and current-head disposition finish without falsely resolving a thread', () => {
  const data = fixture();
  data.threads[0].comments.nodes.push({ author: { login: 'copilot-swe-agent' }, body: `Source-backed disposition <!-- maintenance-disposition:${head} -->` });
  assert.equal(decide(data).state, 'REVIEWED');
  assert.equal(data.threads[0].isResolved, false);
  data.threads[0].comments.nodes[1].body = `<!-- maintenance-disposition:${'b'.repeat(40)} -->`;
  assert.equal(decide(data).state, 'REPAIR');
});

test('waits for latest required checks and native review bound to the exact head', () => {
  const data = fixture();
  data.reviews[0].commit_id = 'b'.repeat(40);
  assert.equal(decide(data).state, 'WAIT');
  data.checks.push({ name: 'validate-harness', id: 99, status: 'in_progress' });
  assert.equal(decide(data).state, 'WAIT');
});

test('failed CI is actionable even before review, but active or idle agent sessions prevent overlap', () => {
  const data = fixture();
  data.reviews = [];
  data.checks[0].conclusion = 'failure';
  assert.equal(decide(data).state, 'REPAIR');
  for (const state of ['queued', 'in_progress', 'idle', 'waiting_for_user', 'unexpected']) {
    data.tasks = [{ state, artifacts: [{ type: 'pull', data: { id: data.pr.id } }] }];
    assert.equal(decide(data).state, 'WAIT', state);
  }
});

test('closed PR stops without dispatch', () => {
  const data = fixture();
  data.pr.state = 'closed';
  assert.equal(decide(data).state, 'CLOSED');
});

for (const mutation of [
  data => { data.pr.base.ref = 'unapproved-branch'; },
  data => { data.pr.base.repo.full_name = 'Azure-Samples/upstream'; },
  data => { data.pr.head.repo.full_name = 'outsider/fork'; },
  data => { data.pr.head.ref = 'master'; },
  data => { data.pr.body = 'not opted in'; },
  data => { data.actor = 'github-actions[bot]'; }
]) {
  test(`rejects unsafe scope: ${mutation.toString()}`, () => {
    const data = fixture();
    mutation(data);
    assert.throws(() => decide(data), /BLOCKED/);
  });
}

function fakeApi(data, changeHead = false) {
  const writes = [];
  let reads = 0;
  const api = (endpoint, payload, method) => {
    if (endpoint === 'user') return { login: data.actor };
    if (endpoint.includes('/collaborators/')) return { permission: data.permission };
    if (endpoint === 'graphql') return { data: { repository: { pullRequest: {
      reviewThreads: { pageInfo: { hasNextPage: false }, nodes: data.threads.map(thread =>
        ({ ...thread, comments: { ...thread.comments, pageInfo: { hasNextPage: false } } })) }
    } } } };
    if (endpoint.includes('/check-runs')) return { total_count: data.checks.length, check_runs: data.checks };
    if (endpoint.includes('/actions/runs?')) return { total_count: data.runs.length, workflow_runs: data.runs };
    if (endpoint.startsWith('agents/')) return { tasks: data.tasks };
    if (endpoint.endsWith('/rerun-failed-jobs')) { writes.push({ endpoint, payload }); return null; }
    if (endpoint.includes('/reviews?')) return data.reviews;
    if (endpoint.includes('/comments?')) return data.comments;
    if (endpoint.endsWith('/comments')) { writes.push(payload); return { id: 7 }; }
    if (endpoint.endsWith('/pulls/3')) {
      if (method === 'PATCH') { writes.push({ endpoint, payload, method }); return data.pr; }
      reads++;
      return changeHead && reads > 1 ? { ...data.pr, head: { ...data.pr.head, sha: 'b'.repeat(40) } } : data.pr;
    }
    throw new Error(`Unexpected request: ${endpoint}`);
  };
  return { api, writes };
}

test('dry check never publishes; explicit dispatch writes just the repair request', () => {
  const { api, writes } = fakeApi(fixture());
  assert.equal(reconcile(api, 3).state, 'REPAIR');
  assert.equal(writes.length, 0);
  assert.equal(reconcile(api, 3, true).state, 'DISPATCHED');
  assert.equal(writes.length, 1);
});

test('head change between observation and dispatch prevents a stale request', () => {
  const { api, writes } = fakeApi(fixture(), true);
  assert.equal(reconcile(api, 3, true).state, 'WAIT');
  assert.equal(writes.length, 0);
});

test('authentication failure stops before any mutation', () => {
  assert.throws(() => reconcile(() => { throw new Error('401'); }, 3, true), /401/);
});

test('empty PR cannot be reported as a reviewed upgrade', () => {
  const data = fixture();
  data.pr.changed_files = 0;
  assert.equal(decide(data).state, 'BLOCKED');
});

test('CLI-created owner PR requires a task record bound to the approved custom agent', () => {
  const data = fixture();
  data.pr.user.login = data.actor;
  assert.throws(() => decide(data), /BLOCKED/);
  data.tasks.push({ state: 'completed', custom_agent: { id: 'sample-implementer' },
    artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
  assert.equal(decide(data).state, 'REPAIR');
  data.tasks[0].custom_agent.id = 'different-agent';
  assert.throws(() => decide(data), /BLOCKED/);
});

test('human workflow approval blocks without dispatch after the active agent finishes', () => {
  const data = fixture();
  data.checks = [];
  data.runs.push({ id: 1, name: 'Maintenance validation', head_sha: head,
    conclusion: 'action_required', html_url: 'https://github.com/example/run' });
  data.tasks.push({ id: 'active', state: 'in_progress', artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
  assert.equal(decide(data).state, 'WAIT');
  data.tasks[0].state = 'completed';
  const { api, writes } = fakeApi(data);
  const result = reconcile(api, 3, true);
  assert.equal(result.state, 'BLOCKED');
  assert.match(result.reason, /human workflow execution approval/);
  assert.equal(writes.length, 0);
});

test('approval checks use only the latest current-head run and block action-required check runs', () => {
  const data = fixture();
  data.runs = [
    { id: 1, name: 'Maintenance validation', head_sha: head, conclusion: 'action_required' },
    { id: 2, name: 'Maintenance validation', head_sha: head, status: 'completed', conclusion: 'success' },
    { id: 3, name: 'Maintenance validation', head_sha: 'b'.repeat(40), conclusion: 'action_required' }
  ];
  assert.equal(decide(data).state, 'REPAIR');
  data.checks[0].conclusion = 'action_required';
  assert.equal(decide(data).state, 'BLOCKED');
});

test('completed agent description keeps its content and opt-in while removing only the platform suffix', () => {
  const data = fixture();
  data.threads = [];
  const description = `Agent-authored changes and evidence.\n\n${optIn}`;
  data.pr.body = `${description}\n\n<!-- START COPILOT CODING AGENT SUFFIX -->\nOriginal prompt`;
  const { api, writes } = fakeApi(data);
  assert.equal(reconcile(api, 3, true).state, 'REVIEWED');
  assert.deepEqual(writes, [{ endpoint: `repos/${repository}/pulls/3`, method: 'PATCH', payload: { body: description } }]);
});

test('presentation cleanup never mutates an active task or a dry observation', () => {
  const data = fixture();
  data.pr.body = `Changes\n${optIn}\n<!-- START COPILOT CODING AGENT SUFFIX -->\nPrompt`;
  let mock = fakeApi(data);
  reconcile(mock.api, 3);
  assert.equal(mock.writes.length, 0);
  data.tasks.push({ state: 'in_progress', artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
  mock = fakeApi(data);
  assert.equal(reconcile(mock.api, 3, true).state, 'WAIT');
  assert.equal(mock.writes.length, 0);
});

test('changed head prevents a stale description cleanup', () => {
  const data = fixture();
  data.pr.body = `Changes\n${optIn}\n<!-- START COPILOT CODING AGENT SUFFIX -->\nPrompt`;
  const { api, writes } = fakeApi(data, true);
  assert.equal(reconcile(api, 3, true).state, 'WAIT');
  assert.equal(writes.length, 0);
});

function failedRun(data, attempt = 1) {
  data.checks[0].conclusion = 'failure';
  data.runs = [{ id: 456, name: 'Maintenance validation', head_sha: head,
    status: 'completed', conclusion: 'failure', run_attempt: attempt }];
  return data;
}

test('latest cancelled PR task blocks repairs and CI retries even after pushing a new head', () => {
  for (const retry of [false, true]) {
    for (const candidate of [head, 'b'.repeat(40)]) {
      const data = retry ? failedRun(fixture()) : fixture();
      data.pr.head.sha = candidate;
      data.reviews[0].commit_id = candidate;
      if (retry) data.runs[0].head_sha = candidate;
      data.pr.body += '\n<!-- START COPILOT CODING AGENT SUFFIX -->\nPrompt';
      data.tasks = [
        { id: 'cancelled', state: 'cancelled', created_at: '2026-12-01T02:00:00Z',
          artifacts: [{ type: 'pull', data: { id: data.pr.id } }] },
        { id: 'older', state: 'completed', created_at: '2026-12-01T01:00:00Z',
          artifacts: [{ type: 'pull', data: { id: data.pr.id } }] }
      ];
      const { api, writes } = fakeApi(data);
      const result = reconcile(api, 3, true);
      assert.equal(result.state, 'BLOCKED');
      assert.match(result.reason, /cancelled.*maintainer.*explicitly/);
      assert.equal(writes.length, 0);
    }
  }
});

test('newer tasks cannot clear cancellation without explicit maintainer authorization', () => {
  const data = fixture();
  data.tasks = [{ id: 'cancelled', state: 'cancelled', created_at: '2026-12-01T02:00:00Z',
    completed_at: '2026-12-01T02:00:00Z',
    artifacts: [{ type: 'pull', data: { id: data.pr.id } }] }];
  data.tasks.push({ id: 'unrelated', state: 'cancelled', created_at: '2026-12-01T03:00:00Z',
    artifacts: [{ type: 'pull', data: { id: 999 } }] });
  assert.equal(decide(data).state, 'BLOCKED');
  data.tasks.push({ id: 'resumed', state: 'in_progress', created_at: '2026-12-01T03:00:00Z',
    artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
  assert.equal(decide(data).state, 'BLOCKED');
  data.comments.push({ user: { login: data.actor }, created_at: '2026-12-01T04:00:00Z',
    body: '<!-- maintenance-resume:v1 task=cancelled -->' });
  assert.equal(decide(data).state, 'WAIT');
  data.tasks[2].state = 'completed';
  assert.equal(decide(data).state, 'REPAIR');
  data.tasks.reverse();
  assert.equal(decide(data).state, 'REPAIR');
});

test('resume authorization must come from the verified maintainer and follow the latest cancellation', () => {
  const data = failedRun(fixture());
  data.tasks = [{ id: 'cancelled', state: 'cancelled', created_at: '2026-12-01T01:00:00Z',
    completed_at: '2026-12-01T02:00:00Z', artifacts: [{ type: 'pull', data: { id: data.pr.id } }] }];
  const authorization = { user: { login: 'outsider' }, created_at: '2026-12-01T03:00:00Z',
    body: '<!-- maintenance-resume:v1 task=cancelled -->' };
  data.comments.push(authorization);
  assert.equal(decide(data).state, 'BLOCKED');
  authorization.user.login = implementer;
  assert.equal(decide(data).state, 'BLOCKED');
  authorization.user.login = data.actor;
  authorization.created_at = '2026-12-01T01:30:00Z';
  assert.equal(decide(data).state, 'BLOCKED');
  authorization.created_at = '2026-12-01T03:00:00Z';
  authorization.body = '<!-- maintenance-resume:v1 task=another-task -->';
  assert.equal(decide(data).state, 'BLOCKED');
  authorization.body = '<!-- maintenance-resume:v1 task=cancelled -->';
  assert.equal(decide(data).state, 'RETRY_CI');
  delete data.tasks[0].completed_at;
  assert.equal(decide(data).state, 'BLOCKED');
  data.tasks[0].updated_at = '2026-12-01T02:00:00Z';
  assert.equal(decide(data).state, 'RETRY_CI');
  data.tasks[0].updated_at = 'invalid';
  assert.equal(decide(data).state, 'BLOCKED');
  data.tasks.push({ id: 'cancelled-again', state: 'cancelled', created_at: '2026-12-01T04:00:00Z',
    artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
  assert.equal(decide(data).state, 'BLOCKED');
});

test('ambiguous task ordering after cancellation fails closed', () => {
  const data = fixture();
  data.tasks = [{ state: 'cancelled', created_at: '2026-12-01T02:00:00Z',
    artifacts: [{ type: 'pull', data: { id: data.pr.id } }] }];
  for (const created_at of [undefined, 'invalid', '2026-12-01T02:00:00Z']) {
    data.tasks[1] = { state: 'completed', created_at,
      artifacts: [{ type: 'pull', data: { id: data.pr.id } }] };
    assert.equal(decide(data).state, 'BLOCKED');
  }
});

test('cancellation during the final snapshot prevents retries, repairs and description cleanup', () => {
  for (const retry of [false, true]) {
    for (const suffix of [false, true]) {
      const data = retry ? failedRun(fixture()) : fixture();
      if (suffix) data.pr.body += '\n<!-- START COPILOT CODING AGENT SUFFIX -->\nPrompt';
      const { api, writes } = fakeApi(data);
      let taskReads = 0;
      const changingApi = (...args) => {
        if (args[0].startsWith('agents/') && ++taskReads === 2) {
          data.tasks.push({ state: 'cancelled', created_at: '2026-12-01T02:00:00Z',
            artifacts: [{ type: 'pull', data: { id: data.pr.id } }] });
        }
        return api(...args);
      };
      assert.equal(reconcile(changingApi, 3, true).state, 'WAIT');
      assert.equal(writes.length, 0);
    }
  }
});

test('CI retry count persists in GitHub and hands exhausted failures to agent repair', () => {
  for (const conclusion of ['failure', 'timed_out', 'startup_failure']) {
    const data = failedRun(fixture());
    data.runs[0].conclusion = conclusion;
    assert.deepEqual(decide(data), { state: 'RETRY_CI', head, run: 456, attempt: 2, limit: 3 });
    data.runs[0].run_attempt = 2;
    assert.equal(decide(data).attempt, 3);
    data.runs[0].run_attempt = 3;
    assert.equal(decide(data).state, 'REPAIR');
  }
});

test('CI retries never apply to approval, pending, cancelled, stale or unrelated runs', () => {
  const data = failedRun(fixture());
  data.runs[0].conclusion = 'action_required';
  assert.equal(decide(data).state, 'BLOCKED');
  data.runs[0].status = 'in_progress';
  data.runs[0].conclusion = null;
  assert.equal(decide(data).state, 'WAIT');
  data.runs[0].status = 'completed';
  data.runs[0].conclusion = 'cancelled';
  assert.equal(decide(data).state, 'BLOCKED');
  data.runs[0].conclusion = 'failure';
  data.runs[0].head_sha = 'b'.repeat(40);
  assert.equal(decide(data).state, 'REPAIR');
  data.runs[0].head_sha = head;
  data.runs[0].name = 'Unrelated workflow';
  assert.equal(decide(data).state, 'REPAIR');
});

test('missing CI retry count and exhausted unstarted jobs block instead of looping', () => {
  const data = failedRun(fixture());
  delete data.runs[0].run_attempt;
  assert.equal(decide(data).state, 'BLOCKED');
  data.runs[0].run_attempt = 3;
  data.checks = [];
  assert.equal(decide(data).state, 'BLOCKED');
});

test('retry dispatch targets only failed jobs once per run attempt and dry observation never writes', () => {
  const { api, writes } = fakeApi(failedRun(fixture()));
  const pending = new Set();
  assert.equal(reconcile(api, 3).state, 'RETRY_CI');
  assert.equal(writes.length, 0);
  assert.equal(reconcile(api, 3, true, pending).state, 'RETRIED_CI');
  assert.deepEqual(writes, [{ endpoint: `repos/${repository}/actions/runs/456/rerun-failed-jobs`, payload: {} }]);
  assert.equal(reconcile(api, 3, true, pending).state, 'WAIT');
  assert.equal(writes.length, 1);
});

test('changed head prevents stale CI retry dispatch', () => {
  const { api, writes } = fakeApi(failedRun(fixture()), true);
  assert.equal(reconcile(api, 3, true).state, 'WAIT');
  assert.equal(writes.length, 0);
});

test('GitHub client accepts an empty successful rerun response', () => {
  const api = client('gh', (executable, args, options) => {
    assert.equal(executable, 'gh');
    assert.deepEqual(args, ['api', 'example/rerun-failed-jobs', '--method', 'POST', '--input', '-']);
    assert.equal(options.input, '{}');
    return '';
  });
  assert.equal(api('example/rerun-failed-jobs', {}), null);
});

test('cancelled required checks do not trigger agent repair', () => {
  const data = fixture();
  data.checks[0].conclusion = 'cancelled';
  const { api, writes } = fakeApi(data);
  assert.equal(reconcile(api, 3, true).state, 'BLOCKED');
  assert.equal(writes.length, 0);
});

test('required-job cancellation or approval gates take precedence over a failed workflow retry', () => {
  for (const conclusion of ['cancelled', 'action_required']) {
    const data = failedRun(fixture());
    data.checks[1].conclusion = conclusion;
    const { api, writes } = fakeApi(data);
    assert.equal(reconcile(api, 3, true).state, 'BLOCKED');
    assert.equal(writes.length, 0);
  }
});

test('upstream controller requires a maintainer user with verified write permission', () => {
  for (const permission of ['read', 'triage', undefined]) {
    const data = fixture();
    data.permission = permission;
    const { api, writes } = fakeApi(data);
    assert.throws(() => reconcile(api, 3, true), /maintainer user credential/);
    assert.equal(writes.length, 0);
  }
});