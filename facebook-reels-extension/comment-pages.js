'use strict';

function getCommentPage(address) {
    const url = new URL(address || 'about:blank');
    if (url.protocol !== 'https:' || url.port || url.username || url.password) return null;
    const path = url.pathname.replace(/\/$/, '');
    let match;
    switch (url.hostname.replace(/^www\./, '')) {
        case 'facebook.com':
            match = path.match(/^\/reel\/(\d+)$/);
            return match && { site: 'Facebook', id: match[1], url: url.origin + path };
        case 'instagram.com':
            match = path.match(/^\/(?:[\w.]+\/)?reel\/([\w-]+)$/);
            return match && { site: 'Instagram', id: match[1], url: url.origin + path };
        case 'tiktok.com':
            match = path.match(/^\/@[\w.-]+\/(?:video|photo)\/(\d+)$/);
            return match && { site: 'TikTok', id: match[1], url: url.origin + path };
        case 'reddit.com':
        case 'old.reddit.com':
            match = path.match(/^\/(?:r\/[\w]+\/|user\/[\w-]+\/)?comments\/([a-z0-9]+)(?:\/[\w-]+){0,2}$/i);
            return match && { site: 'Reddit', id: match[1], url: url.origin + path };
        default:
            return null;
    }
}
