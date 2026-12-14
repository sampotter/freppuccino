import http from 'node:http';
import { readFileSync, writeFileSync } from 'node:fs';
import { extname, join } from 'node:path';
const dir = new URL('.', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');
const out = process.argv[2] || 'bench_results.json';
const types = { '.html': 'text/html', '.mjs': 'text/javascript', '.js': 'text/javascript', '.json': 'application/json' };
const srv = http.createServer((req, res) => {
  if (req.method === 'POST') {
    let body = ''; req.on('data', c => body += c); req.on('end', () => {
      if (req.url === '/log') { console.log('[page]', body); res.end('ok'); return; }
      writeFileSync(join(dir, out), body); res.end('ok'); console.log('RESULT WRITTEN', body.length); setTimeout(() => process.exit(0), 200);
    }); return;
  }
  let body = null, f = join(dir, decodeURIComponent(req.url.split('?')[0]));
  try { body = readFileSync(f); } catch { }
  if (body === null) { res.writeHead(404); res.end('nf'); return; }
  res.writeHead(200, { 'Content-Type': types[extname(f)] || 'text/plain', 'Cache-Control': 'no-store' }); res.end(body);
});
srv.listen(8791, '127.0.0.1', () => console.log('listening'));
setTimeout(() => { console.log('TIMEOUT'); process.exit(2); }, +(process.argv[3] || 540000));
