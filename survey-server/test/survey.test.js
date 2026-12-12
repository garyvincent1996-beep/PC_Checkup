import test from 'node:test';
import assert from 'node:assert/strict';
import worker from '../src/index.js';

const good = { age: '65-74', experience: 'basic', use: 'everyday', appVersion: '0.5.0.0' };

function fakeEnv({ allowed = true, broken = false } = {}) {
  const rows = [];
  const run = (values) => async () => {
    if (broken) throw new Error('down');
    rows.push(values);
  };
  return {
    rows,
    LIMITER: { limit: async () => ({ success: allowed }) },
    DB: { prepare: () => ({ bind: (...values) => ({ run: run(values) }) }) },
  };
}

async function send(body, env = fakeEnv(), { method = 'POST', path = '/survey', type = 'application/json' } = {}) {
  const init = { method, headers: { 'Content-Type': type, 'CF-Connecting-IP': '203.0.113.9' } };
  if (method === 'POST') init.body = typeof body === 'string' ? body : JSON.stringify(body);
  const response = await worker.fetch(new Request('https://x.example' + path, init), env);
  return { status: response.status, rows: env.rows };
}

test('stores only the choices, the version, and the day', async () => {
  const { status, rows } = await send(good);
  assert.equal(status, 204);
  assert.equal(rows.length, 1);
  assert.match(rows[0][0], /^\d{4}-\d\d-\d\d$/);
  assert.deepEqual(rows[0].slice(1), ['65-74', 'basic', 'everyday', '0.5.0.0']);
});

test('refuses answers from anyone under 18', async () => {
  const { status, rows } = await send({ ...good, age: 'under-18' });
  assert.equal(status, 400);
  assert.equal(rows.length, 0);
});

test('refuses anything that is not exactly a survey', async () => {
  const { use, ...missing } = good;
  const bad = [
    missing,
    { ...good, name: 'Jane' },
    { ...good, age: 'my name is Jane' },
    { ...good, age: ['65-74'] },
    { ...good, appVersion: '<b>' },
    { ...good, appVersion: 5 },
    [],
    [good],
    'null',
    '"x"',
    '',
    'not json',
    JSON.stringify(good) + ' '.repeat(2000),
  ];
  for (const body of bad) {
    const { status, rows } = await send(body);
    assert.equal(status, 400, JSON.stringify(body).slice(0, 80));
    assert.equal(rows.length, 0);
  }
});

test('only answers POST /survey with JSON', async () => {
  assert.equal((await send(good, fakeEnv(), { path: '/' })).status, 404);
  assert.equal((await send(good, fakeEnv(), { method: 'GET' })).status, 405);
  assert.equal((await send(good, fakeEnv(), { type: 'text/plain' })).status, 415);
});

test('asks the app to try later when busy or broken', async () => {
  const busy = await send(good, fakeEnv({ allowed: false }));
  assert.equal(busy.status, 429);
  assert.equal(busy.rows.length, 0);
  assert.equal((await send(good, fakeEnv({ broken: true }))).status, 503);
});
