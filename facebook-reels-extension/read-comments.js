(() => {
    'use strict';

    const reel = location.pathname.match(/^\/reel\/(\d+)\/?$/);
    if (location.origin !== 'https://www.facebook.com' || !reel) return { error: 'Open a Facebook Reel first.' };
    const articleSelector = 'article, [role="article"]';
    const { visible, text: renderedText } = globalThis.snatchrCommentDom;
    const warning = [...document.querySelectorAll('h1, h2, [role="alert"], [role="dialog"]')]
        .some(node => visible(node) && /(?:suspect|detected) automated behavior on your account/i.test(node.innerText));
    if (warning) return { error: 'Facebook displayed an automated-behavior warning.' };

    const comments = new Map();
    const replies = new Map();
    const conflicts = new Set();
    for (const article of document.querySelectorAll(articleSelector)) {
        if (!visible(article)) continue;
        const owned = selector => [...article.querySelectorAll(selector)]
            .filter(node => node.closest(articleSelector) === article && visible(node));
        const links = owned('a[href]');
        const ids = new Map();
        for (const link of links) {
            const url = new URL(link.href, location.href);
            if (url.origin !== location.origin || url.pathname.replace(/\/$/, '') !== '/reel/' + reel[1]) continue;
            const parent = url.searchParams.get('comment_id');
            const reply = url.searchParams.get('reply_comment_id');
            if (!/^\d+$/.test(parent || '') || (reply !== null && !/^\d+$/.test(reply))) continue;
            const key = parent + '/' + (reply || '');
            if (!ids.has(key)) ids.set(key, { parent, reply, permalinks: [] });
            ids.get(key).permalinks.push(link);
        }
        if (ids.size !== 1) continue;
        const [{ parent, reply, permalinks }] = ids.values();
        const relativeTime = /^(?:just now|today|yesterday|\d+\s*(?:s|sec(?:onds?)?|m|min(?:utes?)?|h|hr(?:s)?|hours?|d|days?|w|wk(?:s)?|weeks?|mo|months?|y|yr(?:s)?|years?)(?:\s+ago)?)$/i;
        const timeNode = permalinks.map(link => link.querySelector('time, abbr[data-utime]') ||
            (relativeTime.test(link.innerText.trim()) ? link : null)).find(Boolean) ||
            owned('time[datetime], abbr[data-utime]')[0];
        const time = timeNode?.innerText.trim() || timeNode?.getAttribute('datetime') || null;
        const authorLink = links.find(link => {
            const url = new URL(link.href, location.href);
            return link.innerText.trim() && url.origin === location.origin &&
                /^\/(?:profile\.php|people\/.+|[A-Za-z0-9._-]+)\/?$/.test(url.pathname);
        });
        const body = owned('[dir="auto"], img[alt]').filter(node => {
            const enclosingLink = node.closest('a[href]');
            return (!enclosingLink || enclosingLink !== authorLink) &&
                (!timeNode || !timeNode.contains(node)) &&
                (!authorLink || !node.contains(authorLink)) &&
                !node.parentElement.closest('[dir="auto"]')?.closest(articleSelector)?.isSameNode(article);
        }).map(node => renderedText(node, timeNode && node.contains(timeNode) ? [timeNode] : [])).filter(Boolean);
        const reaction = owned('[aria-label]').map(node =>
            (node.getAttribute('aria-label') || '').match(/^(?:all reactions:\s*)?(\d[\d,]*)(?: reactions?)?$/i))
            .find(Boolean);
        const count = reaction ? Number(reaction[1].replace(/,/g, '')) : 0;
        const row = {
            comment_id: reply || parent,
            author: authorLink?.innerText.trim() || '',
            time,
            text: body.join('\n'),
            reaction_count: count <= 2147483647 ? count : 0,
            replies: []
        };
        if (!reply) {
            if (!comments.has(parent)) comments.set(parent, row);
        } else if (!replies.has(reply)) {
            replies.set(reply, { parent, row });
        } else if (replies.get(reply).parent !== parent) {
            conflicts.add(reply);
        }
    }
    if (!comments.size) return { error: 'No opened comments with Facebook comment links were found.' };

    let skipped = 0;
    for (const [id, { parent, row }] of replies) {
        if (conflicts.has(id) || !comments.has(parent)) {
            skipped++;
        } else {
            comments.get(parent).replies.push(row);
        }
    }
    return {
        reel_id: reel[1],
        posts: [{
            comments: [...comments.values()],
            partial_errors: skipped ? [skipped + ' replies skipped because their parent could not be verified.'] : []
        }]
    };
})();
