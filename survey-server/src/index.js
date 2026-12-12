// Receives PC Checkup survey answers. It stores the three choices, the app version, and the day.
// It never stores or logs IP addresses, exact times, or anything else about the sender.
// "under-18" is deliberately not in choices.json, so children's answers are refused.
import choices from './choices.json' with { type: 'json' };

const MAX_BYTES = 1024;
const FIELDS = ['age', 'experience', 'use', 'appVersion'];

const reply = (status, headers) => new Response(null, { status, headers });

function isValid(answer) {
  if (answer === null || typeof answer !== 'object' || Array.isArray(answer)) return false;
  const keys = Object.keys(answer);
  if (keys.length !== FIELDS.length || !FIELDS.every((f) => keys.includes(f))) return false;
  if (!Object.keys(choices).every((q) => choices[q].includes(answer[q]))) return false;
  return typeof answer.appVersion === 'string' && /^\d{1,5}(\.\d{1,5}){1,3}$/.test(answer.appVersion);
}

/** Stops reading as soon as the body is too large, whatever length it claims to be. */
async function readSmallBody(request) {
  if (!request.body) return '';
  const decoder = new TextDecoder();
  let text = '';
  let size = 0;
  for await (const chunk of request.body) {
    size += chunk.byteLength;
    if (size > MAX_BYTES) return '';
    text += decoder.decode(chunk, { stream: true });
  }
  return text + decoder.decode();
}

export default {
  async fetch(request, env) {
    if (new URL(request.url).pathname !== '/survey') return reply(404);
    if (request.method !== 'POST') return reply(405, { Allow: 'POST' });
    if (!(request.headers.get('Content-Type') || '').toLowerCase().startsWith('application/json')) return reply(415);

    // Cloudflare counts recent requests per address to limit abuse. The address isn't saved with the answers.
    const { success } = await env.LIMITER.limit({ key: request.headers.get('CF-Connecting-IP') || 'unknown' });
    if (!success) return reply(429); // The app tries again at a later check.

    let answer;
    try {
      answer = JSON.parse(await readSmallBody(request));
    } catch {
      return reply(400);
    }
    if (!isValid(answer)) return reply(400);

    try {
      await env.DB.prepare('INSERT INTO answers (day, age, experience, usage, app_version) VALUES (?, ?, ?, ?, ?)')
        .bind(new Date().toISOString().slice(0, 10), answer.age, answer.experience, answer.use, answer.appVersion)
        .run();
    } catch {
      return reply(503); // Not stored, so the app should try again.
    }
    return reply(204);
  },
};
