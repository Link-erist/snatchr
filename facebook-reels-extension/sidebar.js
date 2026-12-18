'use strict';

const button = document.getElementById('export');
const more = document.getElementById('more');
const status = document.getElementById('status');
const exportOptions = document.getElementById('export-options');
const formats = {
    json: { description: 'JSON', mime: 'application/json' },
    html: { description: 'HTML', mime: 'text/html' },
    csv: { description: 'CSV', mime: 'text/csv' }
};

async function activeCommentPage() {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    const source = getCommentPage(tab?.url);
    if (!source) {
        throw new Error('Open a Facebook or Instagram Reel, TikTok post, or Reddit thread. Click the Snatchr toolbar icon to grant tab access.');
    }
    return { tabId: tab.id, windowId: tab.windowId, path: new URL(tab.url).pathname, source };
}

const stop = document.getElementById('stop');
let loading = false;
let loadTab;

function loadCommentsStep(expectedPath, runId) {
    if (location.origin !== 'https://www.facebook.com') {
        return { message: 'The Facebook Reel is no longer open.' };
    }
    if (/^\/(?:checkpoint|challenge|two_factor)(?:\/|$)/i.test(location.pathname)) {
        return { message: 'Facebook requires account verification.' };
    }
    if (/^\/(?:login|accounts\/login)(?:[/.]|$)/i.test(location.pathname) ||
        document.querySelector('form[action*="/login"] input[type="password"]')) {
        return { message: 'Facebook requires sign-in.' };
    }
    if (location.pathname !== expectedPath) {
        return { message: 'The active reel changed. Open the extension again.' };
    }
    const visible = element => element.getClientRects().length > 0 &&
        getComputedStyle(element).visibility === 'visible' &&
        !element.closest('[hidden], [aria-hidden="true"]');
    const warning = [...document.querySelectorAll('h1, h2, [role="alert"], [role="dialog"]')]
        .some(element => visible(element) &&
            /automated behavior on your account/i.test(element.innerText));
    if (warning) return { message: 'Facebook displayed an automated-behavior warning.' };

    const now = performance.now();
    const previous = globalThis.snatchrCommentLoad;
    const matches = (element, pattern) => [element.getAttribute('aria-label'), element.innerText]
        .some(label => pattern.test((label || '').replace(/[\u200B-\u200D\uFEFF]/g, '').replace(/\s+/g, ' ').trim()));
    const revealLabel = /^(?:(?:(?:view|show|see|reveal) )?(?:\d[\d,.]* )?(?:more )?hidden (?:comments?|repl(?:y|ies))(?: \(\d[\d,.]*\))?|\d[\d,.]* (?:comments?|repl(?:y|ies)) hidden(?:\s*[·•]\s*(?:view|show|see))?)$/i;
    const moreLabel = /^(?:view|show|see|load) (?:\d[\d,.]* )?more comments(?: \(\d[\d,.]*\))?$/i;
    const buttons = [...document.querySelectorAll('button, [role="button"], [tabindex="0"], a[href="#"]')]
        .filter(element => visible(element) && (!element.matches('a[href]') || element.getAttribute('href') === '#'));
    const findControls = pattern => {
        const found = buttons.filter(element => matches(element, pattern));
        return found.filter(element => !found.some(other => other !== element && other.contains(element)));
    };
    const available = element => !element.matches(':disabled, [aria-disabled="true"]');
    const moreButtons = findControls(moreLabel);
    const revealButtons = findControls(revealLabel);
    const controls = moreButtons.filter(available);
    if (controls.length > 1) return { message: 'More than one View more comments button was found.' };
    const reveal = revealButtons.find(element => element !== previous?.reveal && available(element)) ||
        revealButtons.find(available);
    const next = reveal || controls[0];

    const commentIds = new Set();
    for (const link of document.querySelectorAll('article a[href*="comment_id"], [role="article"] a[href*="comment_id"]')) {
        const url = new URL(link.href, location.href);
        if (url.origin !== location.origin || url.pathname.replace(/\/$/, '') !== expectedPath.replace(/\/$/, '') ||
            !visible(link)) continue;
        const id = url.searchParams.get('comment_id');
        if (id) commentIds.add(id + '/' + (url.searchParams.get('reply_comment_id') || ''));
    }

    const controlPresent = moreButtons.length > 0 || revealButtons.length > 0;
    let readyMs = null;
    if (previous?.runId === runId) {
        if (!next) previous.controlUnavailable = true;
        const grew = [...commentIds].some(id => !previous.ids.has(id));
        const revealedText = previous.revealArticle &&
            previous.revealArticle.innerText !== previous.revealText;
        previous.progress ||= grew || revealedText;
        const finishedReveal = previous.reveal && (!visible(previous.reveal) || !matches(previous.reveal, revealLabel));
        if (controls.length && (grew || previous.controlUnavailable)) {
            previous.readyMs ??= now - previous.clickedAt;
        }
        readyMs = previous.readyMs;
        if (!controlPresent) previous.absentSince ??= now;
        else previous.absentSince = null;
        if (!controlPresent && (previous.progress || finishedReveal) && now - previous.absentSince >= 1500) {
            return { message: 'No more comments to load.', readyMs };
        }
        if (!next || (!previous.progress && !finishedReveal)) {
            return now - previous.clickedAt >= 15000
                ? { message: controlPresent ? 'Facebook did not show any new comments within 15 seconds.'
                    : 'Facebook did not offer another batch within 15 seconds.', readyMs }
                : { waiting: true, readyMs };
        }
    } else if (!next) {
        if (controlPresent) return { message: 'Facebook’s comment controls are busy. Try again when they are available.' };
        return { message: commentIds.size ? 'No more comments to load.' : 'Open the reel’s comments first.' };
    }

    if (previous && now < previous.nextClickAt) return { waiting: true, readyMs };
    if (!commentIds.size && !reveal) return { message: 'No identifiable comments are open on this reel.' };

    const delay = 600 + Math.floor(Math.random() * 201);
    const revealArticle = reveal?.closest('article, [role="article"]');
    globalThis.snatchrCommentLoad = {
        runId, clickedAt: now, nextClickAt: now + delay, ids: commentIds, reveal,
        revealArticle, revealText: revealArticle?.innerText,
        readyMs: null, controlUnavailable: false, progress: false, absentSince: null
    };
    next.click();
    return { clicked: true, revealed: Boolean(reveal), readyMs };
}

stop.addEventListener('click', () => {
    loading = false;
    stop.disabled = true;
    status.textContent += ' Stopped.';
});

chrome.tabs.onActivated.addListener(({ tabId, windowId }) => {
    if (!loading || !loadTab || windowId !== loadTab.windowId || tabId === loadTab.tabId) return;
    loading = false;
    stop.disabled = true;
    status.textContent += ' Stopped after switching tabs.';
});

more.addEventListener('click', async () => {
    loading = true;
    more.disabled = true;
    button.disabled = true;
    exportOptions.hidden = true;
    button.setAttribute('aria-expanded', 'false');
    stop.disabled = false;
    status.hidden = false;
    status.textContent = 'Looking for View more comments…';
    let clicks = 0;
    let reveals = 0;
    let lastReadyMs = null;
    try {
        loadTab = await activeCommentPage();
        const { tabId, path } = loadTab;
        if (loadTab.source.site !== 'Facebook') {
            status.textContent = 'Load more comments in ' + loadTab.source.site + ', then export the opened threads here.';
            return;
        }
        const runId = crypto.randomUUID();
        while (loading) {
            const [{ result }] = await chrome.scripting.executeScript({
                target: { tabId }, args: [path, runId], func: loadCommentsStep
            });
            if (!loading) break;
            if (result?.readyMs != null) lastReadyMs = result.readyMs;
            if (result?.revealed) reveals++;
            else if (result?.clicked) clicks++;
            const timing = lastReadyMs == null ? '' : ' Last next-batch button: about ' +
                (lastReadyMs / 1000).toFixed(2) + ' seconds.';
            const batches = 'Batches requested: ' + clicks + '.' +
                (reveals ? ' Hidden-comment controls opened: ' + reveals + '.' : '') + timing;
            if (!result?.clicked && !result?.waiting) {
                status.textContent = (result?.message || 'Could not read the Facebook comments control.') + ' ' + batches;
                break;
            }
            status.textContent = batches;
            await new Promise(resolve => setTimeout(resolve, 100));
        }
    } catch (error) {
        if (loading) status.textContent = error.message;
    } finally {
        loading = false;
        loadTab = null;
        more.disabled = false;
        button.disabled = false;
        stop.disabled = true;
    }
});

button.addEventListener('click', () => {
    exportOptions.hidden = !exportOptions.hidden;
    button.setAttribute('aria-expanded', String(!exportOptions.hidden));
    if (!exportOptions.hidden) document.getElementById('format').focus();
});

exportOptions.addEventListener('submit', async event => {
    event.preventDefault();
    const format = document.getElementById('format').value;
    const save = document.getElementById('save');
    button.disabled = true;
    more.disabled = true;
    save.disabled = true;
    status.hidden = false;
    status.textContent = 'Choose where to save the export.';
    try {
        const { tabId, source } = await activeCommentPage();
        const { description, mime } = formats[format];
        const file = await showSaveFilePicker({
            suggestedName: source.site + '-' + source.id + '-comments.' + format,
            types: [{ description, accept: { [mime]: ['.' + format] } }],
            excludeAcceptAllOption: true
        });
        status.textContent = 'Reading opened comments…';
        const reader = source.site === 'Facebook' ? 'read-comments.js' : 'read-platform-comments.js';
        const [{ result }] = await chrome.scripting.executeScript({
            target: { tabId }, files: ['comment-pages.js', 'comment-dom.js', reader]
        });
        if (!result || result.error) throw new Error(result?.error || 'Could not read comments from this page.');
        if (source.site === 'Facebook' ? result.reel_id !== source.id : result.source?.url !== source.url) {
            throw new Error('The active post changed before the export was saved.');
        }
        result.source = source;
        const comments = result.posts[0].comments;
        const replies = countReplies(comments);
        const data = serializeComments(result, format);
        const stream = await file.createWritable();
        await stream.write(data);
        await stream.close();
        status.textContent = 'Saved ' + comments.length + ' comments and ' + replies + ' replies to ' + file.name + '.';
        if (result.posts[0].partial_errors.length) status.textContent += ' ' + result.posts[0].partial_errors[0];
    } catch (error) {
        status.textContent = error.name === 'AbortError' ? 'Export canceled.' : error.message;
    } finally {
        button.disabled = false;
        more.disabled = false;
        save.disabled = false;
    }
});
