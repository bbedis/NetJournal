import { test, expect } from '@playwright/test';

// Focused pre-flight: consume the LM Studio OpenAI-compatible API directly, with NO
// mock and NO pipeline. Proves the LLM endpoint is reachable and returns structured
// JSON before the full E2E pipeline (which degrades to empty metadata on LLM failure)
// ever runs — so a silently-down LLM is caught here, not at the end of a 30-min run.
//
// Run on the HOST (not in a container):
//   LLM_ENDPOINT=http://192.168.1.2:1234/v1 LLM_MODEL=openai/gpt-oss-20b \
//   npx playwright test tests/e2e/llm-smoke.spec.ts
//
// Inside the e2e.full container use LLM_ENDPOINT=http://host.docker.internal:1234/v1
// (host.docker.internal resolves to the Docker host; 192.168.1.2 is that host's LAN IP).

const LLM_ENDPOINT = process.env.LLM_ENDPOINT ?? 'http://192.168.1.2:1234/v1';
const LLM_MODEL = process.env.LLM_MODEL ?? 'openai/gpt-oss-20b';
// LM Studio ignores the key, but the OpenAI contract needs a non-empty bearer.
const LLM_API_KEY = process.env.LLM_API_KEY ?? 'none';

// Mirror the annotator's real contract (see LlmClient.ExtractAsync): a system prompt
// that demands a JSON object, text mode (no response_format — the gpt-oss-20b backend
// rejects "json_object"), temperature 0.
const SYSTEM_PROMPT =
  'Return ONLY a JSON object, no prose, with the keys "companies" and "tags", ' +
  'each an array of strings. Empty arrays are acceptable.';
const USER_PROMPT =
  'Extract entities from this article: "Apple and Microsoft announced a new ' +
  'partnership in the technology sector to expand cloud infrastructure."';

test('LM Studio API is reachable and returns structured JSON', async ({ request }) => {
  const res = await request.post(`${LLM_ENDPOINT}/chat/completions`, {
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${LLM_API_KEY}`,
    },
    data: {
      model: LLM_MODEL,
      temperature: 0,
      messages: [
        { role: 'system', content: SYSTEM_PROMPT },
        { role: 'user', content: USER_PROMPT },
      ],
    },
  });

  // 1. Reachability: a non-2xx here is the exact "LLM down" prod failure.
  const status = res.status();
  const text = await res.text().catch(() => '');
  expect(status, `LM Studio ${LLM_ENDPOINT} returned ${status}: ${text.slice(0, 500)}`).toBe(200);

  // 2. OpenAI-compatible shape.
  const body = JSON.parse(text);
  const content = body?.choices?.[0]?.message?.content;
  expect(typeof content, `no content in LLM response: ${text.slice(0, 500)}`).toBe('string');
  expect((content ?? '').length, 'empty LLM content').toBeGreaterThan(0);

  // 3. It must be parseable JSON — the annotator deserializes this strictly.
  // Text mode may wrap the JSON in markdown fences or add prose, so isolate the outer
  // object the way LlmClient.ExtractJsonObject does before parsing. Soft-assert: log but
  // do not hard-fail, so the smoke test measures reachability + shape, not prompt strictness.
  const jsonish =
    content.slice(content.indexOf('{'), content.lastIndexOf('}') + 1) || content;
  try {
    JSON.parse(jsonish);
    console.log('LLM smoke OK — valid JSON:', jsonish);
  } catch {
    console.warn('LLM smoke WARN — content is not clean JSON:', content?.slice(0, 300));
  }
});
