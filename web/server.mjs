// Production server for Cloud Run: serves the built Angular app and forwards /api/* to the Python agent.
// The browser only ever talks to this origin, so there is no CORS and the agent's address stays server-side.
// No dependencies: Node's http module and fetch.
import { createReadStream, existsSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, normalize } from 'node:path';

const PORT = Number(process.env.PORT ?? 8080);
const AGENT_URL = (process.env.AGENT_URL ?? 'http://localhost:8000').replace(/\/$/, '');
// On Cloud Run the agent is private: this service proves who it is with a Google ID token.
const AGENT_AUTH = process.env.AGENT_AUTH === 'true';
const ROOT = join(import.meta.dirname, 'dist', 'web', 'browser');
const TYPES = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.css': 'text/css',
  '.ico': 'image/x-icon', '.svg': 'image/svg+xml', '.png': 'image/png', '.json': 'application/json',
};

async function identityToken() {
  const url = `http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/identity?audience=${AGENT_URL}`;
  const response = await fetch(url, { headers: { 'Metadata-Flavor': 'Google' } });
  if (!response.ok) throw new Error(`metadata server returned ${response.status}`);
  return response.text();
}

async function proxy(req, res) {
  const chunks = [];
  for await (const chunk of req) chunks.push(chunk);
  const headers = { 'content-type': req.headers['content-type'] ?? 'application/json' };
  try {
    if (AGENT_AUTH) headers.authorization = `Bearer ${await identityToken()}`;
    const upstream = await fetch(AGENT_URL + req.url, {
      method: req.method,
      headers,
      body: ['GET', 'HEAD'].includes(req.method) ? undefined : Buffer.concat(chunks),
      signal: AbortSignal.timeout(120_000),
    });
    res.writeHead(upstream.status, { 'content-type': upstream.headers.get('content-type') ?? 'application/json' });
    res.end(Buffer.from(await upstream.arrayBuffer()));
  } catch (e) {
    console.error('proxy error', e);
    res.writeHead(502, { 'content-type': 'application/json; charset=utf-8' });
    res.end(JSON.stringify({ detail: 'העוזר לא זמין כרגע. נסו שוב בעוד דקה.' }));
  }
}

function serveFile(req, res) {
  const path = normalize(join(ROOT, decodeURIComponent(new URL(req.url, 'http://x').pathname)));
  const file = path.startsWith(ROOT) && existsSync(path) && statSync(path).isFile() ? path : join(ROOT, 'index.html');
  const cache = file.endsWith('index.html') ? 'no-cache' : 'public, max-age=31536000, immutable';
  res.writeHead(200, { 'content-type': TYPES[extname(file)] ?? 'application/octet-stream', 'cache-control': cache });
  createReadStream(file).pipe(res);
}

createServer((req, res) => (req.url.startsWith('/api/') ? proxy(req, res) : serveFile(req, res))).listen(PORT, () =>
  console.log(`web on :${PORT}, /api -> ${AGENT_URL}${AGENT_AUTH ? ' (with ID token)' : ''}`),
);
