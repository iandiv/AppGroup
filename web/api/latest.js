// Vercel Function: GET /api/latest
// Returns only the newest version numbers, as a hint for AppGroup. It never returns download links.
// Optional env var GITHUB_TOKEN (read-only, no scopes needed for a public repo) raises GitHub's limit from 60 to 5000 calls per hour.
import { createHash } from 'node:crypto';

const REPO = 'iandiv/AppGroup';
const APP_TAG = /^[vV]?\d+\.\d+(\.\d+)?(-[0-9A-Za-z.]+)?$/;   // same rule as UpdateChecker.cs
const EXT_TAG = /^agx-(.+)-v(\d+\.\d+(?:\.\d+)*)$/i;           // agx-<id>-v<version>, same as ExtensionUpdateChecker.cs

export default async function handler(req, res) {
  try {
    const headers = { 'User-Agent': 'appgroup-update-feed', Accept: 'application/vnd.github+json' };
    if (process.env.GITHUB_TOKEN) headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`;

    const r = await fetch(`https://api.github.com/repos/${REPO}/releases?per_page=100`, { headers });
    if (!r.ok) throw new Error(`GitHub ${r.status}`);
    const releases = await r.json();   // newest first

    let app = null;
    const ext = {};
    for (const rel of releases) {
      if (rel.draft || rel.prerelease) continue;
      const tag = rel.tag_name || '';
      const m = EXT_TAG.exec(tag);
      if (m) {
        if (!(rel.assets || []).some(a => a.name.toLowerCase().endsWith('.agx'))) continue;
        if (!(m[1] in ext)) ext[m[1]] = m[2];                  // newest release of each extension
      } else if (!app && APP_TAG.test(tag)) {
        app = tag.replace(/^[vV]/, '');                        // newest app release
      }
    }

    const body = JSON.stringify({ app, ext });
    const etag = `"${createHash('sha1').update(body).digest('hex').slice(0, 16)}"`;
    res.setHeader('Cache-Control', 'public, s-maxage=300, stale-while-revalidate=600');
    res.setHeader('ETag', etag);
    if ((req.headers['if-none-match'] || '').replace(/^W\//, '') === etag) return res.status(304).end();
    res.setHeader('Content-Type', 'application/json');
    return res.status(200).send(body);
  } catch (e) {
    res.setHeader('Cache-Control', 'no-store');
    return res.status(502).json({ error: 'upstream' });
  }
}
