import test from 'node:test';
import assert from 'node:assert/strict';
import { pending } from './discord-reports.mjs';

test('limits results to this forum, skips wrench tags and reactions, and pages archives', async () => {
  const thread = id => ({ id, parent_id: '123', name: id, message_count: 1 });
  const responses = new Map([
    ['/channels/123', { type: 15, guild_id: '456', available_tags: [{ id: 'fixed', emoji_name: '🔧' }] }],
    ['/guilds/456/threads/active', { threads: [
      { ...thread('1'), applied_tags: ['fixed'] }, thread('2'), thread('3'),
      { ...thread('4'), parent_id: '999' }, { ...thread('5'), flags: 2 }, thread('8')
    ] }],
    ['/channels/123/threads/archived/public?limit=100', {
      threads: [{ ...thread('6'), thread_metadata: { archive_timestamp: 'a:b' } }], has_more: true
    }],
    ['/channels/123/threads/archived/public?limit=100&before=a%3Ab', { threads: [thread('7')] }],
    ['/channels/2/messages/2', { reactions: [{ emoji: { name: '🔧' }, count: 1 }] }],
    ['/channels/3/messages/3', { content: 'bug', reactions: [{ emoji: { name: '👍' }, count: 2 }] }],
    ['/channels/8/messages/8', null],
    ['/channels/6/messages/6', { content: 'old bug' }],
    ['/channels/7/messages/7', { content: 'older bug' }]
  ]);
  const reports = await pending(async path => {
    assert.ok(responses.has(path), path);
    return responses.get(path);
  }, '123');
  assert.deepEqual(reports.map(r => r.id), ['3', '6', '7']);
});
