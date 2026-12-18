'use strict';

function escapeHtml(value) {
    const entities = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };
    return String(value ?? '').replace(/[&<>"']/g, character => entities[character]);
}

function commentHtml(comment) {
    const replies = comment.replies.length
        ? '<ul class="replies" aria-label="Replies">' + comment.replies.map(commentHtml).join('') + '</ul>'
        : '';
    const time = comment.time ? '<span class="time">' + escapeHtml(comment.time) + '</span>' : '';
    const reactionCount = Number(comment.reaction_count);
    const reactions = reactionCount > 0
        ? '<div class="reactions">' + reactionCount.toLocaleString('en') + (reactionCount === 1 ? ' reaction' : ' reactions') + '</div>'
        : '';
    return '<li class="comment"><div class="byline"><strong>' + escapeHtml(comment.author || 'Unknown author') +
        '</strong>' + time + '</div><p class="message">' + escapeHtml(comment.text) + '</p>' + reactions + replies + '</li>';
}

function csvCell(value) {
    const text = String(value ?? '');
    const safe = typeof value === 'string' && /^(?:[\t\r\n]|\s*[=+\-@＝＋－＠])/u.test(text) ? "'" + text : text;
    return '"' + safe.replace(/"/g, '""') + '"';
}

function countReplies(comments) {
    return comments.reduce((total, comment) => total + comment.replies.length + countReplies(comment.replies), 0);
}

function serializeComments(result, format) {
    if (format === 'json') return JSON.stringify(result, null, 2);
    const comments = result.posts.flatMap(post => post.comments);
    if (format === 'html') {
        const replyCount = countReplies(comments);
        const count = (value, singular, plural) => value.toLocaleString('en') + ' ' + (value === 1 ? singular : plural);
        const issues = result.posts.flatMap(post => post.partial_errors)
            .map(issue => '<p class="issue">' + escapeHtml(issue) + '</p>').join('');
        const source = getCommentPage(result.source?.url);
        const title = source ? source.site + ' comments' : 'Comments';
        const sourceLink = source
            ? '<a href="' + escapeHtml(source.url) + '">Open on ' + escapeHtml(source.site) + '</a>' : '';
        return `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>${title}</title><style>
*{box-sizing:border-box}
body{margin:0;background:#edf3f9;color:#182c42;font:16px/1.55 system-ui,sans-serif}
.page{width:min(100% - 32px,780px);margin:40px auto 64px}
.summary{background:#12324e;color:#fff;border-radius:18px;padding:28px 32px;margin-bottom:20px}
h1{margin:0;font-size:clamp(1.5rem,5vw,2.2rem);line-height:1.15;letter-spacing:-.025em}
.meta{display:flex;flex-wrap:wrap;justify-content:space-between;gap:8px 24px;margin-top:12px;color:#deeaf7}
.meta a{color:#b9ddff;text-underline-offset:3px}
.threads,.replies{padding:0;margin:0;list-style:none}
.threads>.comment{background:white;border:1px solid #d7e2ef;border-radius:14px;padding:18px 22px;margin:0 0 12px}
.byline{display:flex;align-items:baseline;flex-wrap:wrap;gap:4px 12px;overflow-wrap:anywhere}
.time,.reactions{font-size:.85rem;color:#50677e}
.message{margin:6px 0 0;white-space:pre-wrap;overflow-wrap:anywhere}
.reactions{margin-top:8px}
.replies{margin-top:14px;padding-left:14px;border-left:2px solid #b5cbe3}
.replies>.comment{background:#f3f7fb;border-radius:8px;padding:10px 14px;margin:8px 0}
.issue{color:#59401d;background:#fff5e4;border-radius:8px;padding:8px 12px}
@media(max-width:480px){.page{margin-top:16px}.summary{padding:20px}.threads>.comment{padding:14px}.replies{padding-left:8px}}
@media print{body,.summary{background:white;color:black}.meta,.meta a{color:black}.comment{break-inside:avoid}}
</style></head><body><main class="page"><header class="summary"><h1>${title}</h1>
<div class="meta"><span>${count(comments.length, 'comment', 'comments')} · ${count(replyCount, 'reply', 'replies')}</span>${sourceLink}</div>
</header>${issues}<ul class="threads">${comments.map(commentHtml).join('')}</ul></main></body></html>`;
    }
    if (format !== 'csv') throw new Error('Unknown export format.');

    const rows = [['type', 'comment_id', 'parent_comment_id', 'author', 'time', 'text', 'reaction_count']];
    function append(comment, parentId = '') {
        rows.push([parentId ? 'reply' : 'comment', comment.comment_id, parentId, comment.author, comment.time,
            comment.text, comment.reaction_count]);
        for (const reply of comment.replies) append(reply, comment.comment_id);
    }
    comments.forEach(comment => append(comment));
    return '\uFEFF' + rows.map(row => row.map(csvCell).join(',')).join('\r\n') + '\r\n';
}
