// Node 20+. Run from the repository root, e.g. node tools/discord-reports.mjs <forum-id> --titles
// GET only. --active skips archives, --attachments includes replies and saves images and logs locally.
import { mkdir, writeFile } from 'node:fs/promises';
import { setTimeout as delay } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';

export async function pending(get, forum, includeArchived = true) {
  if (!/^\d+$/.test(forum)) throw Error('Pass the numeric bug forum channel ID');
  const channel = await get('/channels/' + forum);
  if (channel.type !== 15) throw Error('Expected a Discord forum');
  const fixed = new Set(channel.available_tags.filter(t => t.emoji_name === '🔧').map(t => t.id));
  const threads = new Map();
  function collect(page) {
    for (const t of page.threads) {
      if (t.parent_id === forum && !(t.flags & 2) && !t.applied_tags?.some(id => fixed.has(id)))
        threads.set(t.id, t);
    }
  }
  collect(await get('/guilds/' + channel.guild_id + '/threads/active'));
  if (includeArchived) {
    let cursor = '';
    do {
      const page = await get('/channels/' + forum + '/threads/archived/public?limit=100' + cursor);
      collect(page);
      if (!page.has_more) break;
      const next = '&before=' + encodeURIComponent(page.threads.at(-1).thread_metadata.archive_timestamp);
      if (cursor === next) throw Error('Archived threads stopped advancing');
      cursor = next;
    } while (true);
  }
  const reports = [];
  for (const t of threads.values()) {
    const post = await get('/channels/' + t.id + '/messages/' + t.id);
    if (!post) continue; // The author deleted the starter message.
    if (post.reactions?.some(r => r.emoji.name === '🔧' && r.count > 0)) continue;
    reports.push({ id: t.id, title: t.name, body: post.content, replies: t.message_count, attachments: post.attachments ?? [] });
  }
  return reports;
}

async function main() {
  let token = process.env.DISCORD_BOT_TOKEN;
  if (!token && process.stdin.isTTY) {
    process.stderr.write('Bot token (hidden): ');
    process.stdin.setRawMode(true);
    token = '';
    for await (const chunk of process.stdin) {
      if (chunk.includes(3)) process.exit(1);
      token += chunk.toString();
      if (/[\r\n]/.test(token)) break;
    }
    process.stdin.setRawMode(false);
    token = token.trim();
  }
  if (!token) throw Error('Set DISCORD_BOT_TOKEN or use an interactive terminal');
  async function get(path) {
    for (let attempt = 0; attempt < 5; attempt++) {
      const res = await fetch('https://discord.com/api/v10' + path, {
        redirect: 'error', headers: { Authorization: 'Bot ' + token }
      });
      if (res.status === 429) {
        await delay(1000 * (await res.json()).retry_after + 100);
        continue;
      }
      if (res.status === 404 && path.includes('/messages/') && (await res.clone().json()).code === 10008) {
        console.error('Deleted starter message in thread ' + path.split('/')[2]);
        return null;
      }
      if (!res.ok) throw Error('Discord GET ' + path + ' returned ' + res.status + ' ' + (await res.json()).message);
      return res.json();
    }
    throw Error('Discord rate limit persisted');
  }
  const reports = await pending(get, process.argv[2], !process.argv.includes('--active'));
  if (reports.length && reports.every(r => !r.body)) console.error('No post text returned. Check Message Content Intent.');
  if (process.argv.includes('--attachments')) {
    const directory = new URL('../docs/internal/discord-reports/', import.meta.url);
    await mkdir(directory, { recursive: true });
    for (const report of reports) {
      if (report.replies > 0) {
        const messages = await get('/channels/' + report.id + '/messages?limit=100');
        report.comments = [];
        for (const message of messages) {
          if (message.id === report.id) continue;
          report.comments.push(message.content);
          report.attachments.push(...message.attachments);
        }
      }
      for (const file of report.attachments) {
        const url = new URL(file.url);
        const log = /\.log(\.err)?$/i.test(file.filename);
        if (url.origin !== 'https://cdn.discordapp.com' || !url.pathname.startsWith('/attachments/' + report.id + '/')
            || !/^\d+$/.test(file.id) || (!log && !/^image\/(png|jpeg|webp)$/.test(file.content_type)) || file.size > 25_000_000) continue;
        const res = await fetch(url, { redirect: 'error' });
        if (!res.ok) throw Error('Attachment request failed: ' + res.status);
        const name = report.id + '-' + file.id + '.' + (log ? 'log' : file.content_type.slice(6));
        await writeFile(new URL(name, directory), new Uint8Array(await res.arrayBuffer()));
      }
    }
  }
  for (const report of reports) report.attachments = report.attachments.map(a => a.filename);
  console.log(JSON.stringify(process.argv.includes('--titles') ? reports.map(r => [r.id, r.title]) : reports, null, 2));
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  main().catch(error => { console.error(error.message); process.exitCode = 1; });
