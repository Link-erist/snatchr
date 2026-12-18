(() => {
    'use strict';

    const source = getCommentPage(location.href);
    if (!source || source.site === 'Facebook') return { error: 'Open a supported post first.' };
    const { visible, text } = globalThis.snatchrCommentDom;
    const challenge = [...document.querySelectorAll('h1, h2, [role="alert"], [role="dialog"]')].some(node =>
        visible(node) && /automated behavior on your account|verify (?:that )?you(?:'re| are) human|unusual activity/i.test(node.innerText));
    if (challenge) return { error: source.site + ' is asking for verification. Comment export stopped.' };

    const records = new Map();
    const value = node => node?.innerText?.trim() || node?.getAttribute('datetime') || null;
    function add(id, parent, author, body, time, reactions) {
        if (!id || records.has(id)) return;
        const count = Number(String(reactions ?? '').replace(/[ ,]/g, ''));
        const reaction_count = Number.isInteger(count) && Math.abs(count) <= 2147483647 ? count : 0;
        records.set(id, { parent, row: { comment_id: id, author: author || '', text: body, time, reaction_count, replies: [] } });
    }

    function reddit() {
        for (const row of document.querySelectorAll('shreddit-comment[thingid], shreddit-comment[thing-id], .comment[data-fullname]')) {
            if (!visible(row)) continue;
            const selector = 'shreddit-comment, .comment[data-fullname]';
            const own = query => [...row.querySelectorAll(query)].find(node => node.closest(selector) === row && visible(node));
            const id = row.getAttribute('thingid') || row.getAttribute('thing-id') || row.getAttribute('data-fullname');
            const enclosing = row.parentElement.closest(selector);
            const parent = row.getAttribute('parentid') || row.getAttribute('parent-id') ||
                enclosing?.getAttribute('thingid') || enclosing?.getAttribute('thing-id') || enclosing?.getAttribute('data-fullname');
            const body = own('[slot="comment"], .usertext-body .md');
            if (!body) continue;
            const time = own('time, faceplate-timeago');
            add(id, parent?.startsWith('t1_') ? parent : null, row.getAttribute('author') || value(own('a.author')),
                text(body), value(time) || time?.getAttribute('ts') || null, row.getAttribute('score') || value(own('.score.unvoted')));
        }
    }

    function instagram() {
        const profile = /^\/[\w.]{1,40}\/?$/;
        const commentLink = /\/c\/(\d+)(?:\/|$)/;
        const roots = new Map();
        const profileLink = node => [...node.querySelectorAll('a[href]')].find(a =>
            a.origin === location.origin && profile.test(a.pathname) && value(a) && visible(a));
        for (const time of document.querySelectorAll('time[datetime]')) {
            if (!visible(time)) continue;
            const link = time.closest('a[href]');
            const knownId = link?.pathname.match(commentLink)?.[1];
            for (let item = time.parentElement; item && item !== document.body; item = item.parentElement) {
                if (item.querySelectorAll('time[datetime]').length > 1) break;
                const author = profileLink(item);
                const id = knownId || item.getAttribute('data-comment-id');
                const actions = [...item.querySelectorAll('button, [role="button"]')];
                if (!author || (!id && !actions.some(action => /^reply$/i.test(value(action) || '')))) continue;
                const body = text(item, [author, link && item.contains(link) ? link : time, ...actions]);
                if (!body) continue;
                roots.set(item, { id: id || 'instagram-visible-' + (roots.size + 1), author: value(author), body, time: value(time) });
                break;
            }
        }
        for (const [item, row] of roots) {
            let parent = item.closest('[data-parent-comment-id]')?.getAttribute('data-parent-comment-id') ||
                item.getAttribute('data-parent-id');
            for (let group = item.parentElement; !parent && group && group !== document.body; group = group.parentElement) {
                if (roots.has(group)) { parent = roots.get(group).id; break; }
                const members = [...roots].filter(([node]) => group.contains(node));
                if (members.length < 2) continue;
                const replyControl = [...group.querySelectorAll('button, [role="button"]')].find(node =>
                    /^(?:hide|view|see|show)\s+(?:(?:all|more|\d+)\s+)*repl(?:y|ies)\b/i.test(value(node) || ''));
                const repliesGroup = group.matches('[data-replies], [data-comment-thread]') ||
                    Boolean(replyControl && !members.some(([node]) => node.contains(replyControl)));
                if (repliesGroup && members[0][0] !== item) parent = members[0][1].id;
                break;
            }
            add(row.id, parent || null, row.author, row.body, row.time);
        }
    }

    function tiktok() {
        const bodySelector = '[data-e2e="comment-level-1"], [data-e2e="comment-level-2"]';
        const heads = [];
        const replies = [];
        const username = '[data-e2e^="comment-username"]';
        for (const body of document.querySelectorAll(bodySelector)) {
            if (!visible(body)) continue;
            let row = body.parentElement;
            while (row && row !== document.body && !row.querySelector(username) &&
                row.querySelectorAll(bodySelector).length === 1) row = row.parentElement;
            if (!row || row === document.body || !row.querySelector(username) || row.querySelectorAll(bodySelector).length !== 1) continue;
            const identified = row.closest('[data-comment-id]');
            const id = (identified?.querySelectorAll(bodySelector).length === 1 && identified.getAttribute('data-comment-id')) ||
                'tiktok-visible-' + (heads.length + replies.length + 1);
            const item = { row, id, author: value(row.querySelector(username)), body: text(body),
                time: value(row.querySelector('time, [data-e2e="comment-time"], [class*="SpanCreatedTime"]')),
                reactions: value(row.querySelector('[data-e2e="comment-like-count"]')) };
            (body.matches('[data-e2e="comment-level-1"]') ? heads : replies).push(item);
        }
        for (const item of heads) add(item.id, null, item.author, item.body, item.time, item.reactions);
        for (const item of replies) {
            let parent = item.row.closest('[data-parent-comment-id]')?.getAttribute('data-parent-comment-id');
            for (let group = item.row.parentElement; !parent && group && group !== document.body; group = group.parentElement) {
                const matches = heads.filter(head => group.contains(head.row));
                if (matches.length > 1) break;
                if (matches.length === 1) parent = matches[0].id;
            }
            add(item.id, parent || 'unverified-parent', item.author, item.body, item.time, item.reactions);
        }
    }

    ({ Reddit: reddit, Instagram: instagram, TikTok: tiktok })[source.site]();
    const comments = [];
    let skipped = 0;
    for (const [id, { parent, row }] of records) {
        if (!parent) { comments.push(row); continue; }
        const visited = new Set([id]);
        let ancestor = parent;
        while (ancestor && records.has(ancestor) && !visited.has(ancestor)) {
            visited.add(ancestor);
            ancestor = records.get(ancestor).parent;
        }
        if (ancestor) skipped++;
        else records.get(parent).row.replies.push(row);
    }
    if (!comments.length) return { error: 'No exportable comments are visible. Open the comments and expand the threads you want.' };
    return { source, posts: [{ comments, partial_errors: skipped ? [skipped + ' replies skipped because their parent could not be verified.'] : [] }] };
})();
