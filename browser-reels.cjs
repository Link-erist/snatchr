const { chromium } = require('playwright-core');

const [profileDirectory, url] = process.argv.slice(2);

function status(message) {
    process.stdout.write(JSON.stringify({ status: message }) + '\n');
}

async function scan(page, platform, seen, usedTitles) {
    await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 45000 });
    let idle = 0;
    let previousHeight = 0;
    let previousPosition = 0;

    for (;;) {
        const state = await page.evaluate(({ domain, name, pageId }) => {
            const facebook = domain === 'facebook.com';
            const current = new URL(location.href);
            const currentPath = current.pathname.toLowerCase().replace(/\/$/, '');
            const area = facebook ? document.querySelector('main, [role=main]')
                : document.querySelector('main') || document.body;
            const root = document.scrollingElement;
            const pageName = area?.querySelector('h1')?.textContent?.trim();
            const reels = [];
            for (const anchor of area?.querySelectorAll('a[href]') || []) {
                const link = new URL(anchor.href);
                if (link.hostname !== domain && link.hostname !== 'www.' + domain) continue;
                let code;
                if (facebook) {
                    code = /^\/reels?\/(\d+)\/?$/.exec(link.pathname)?.[1];
                    if (!code) continue;
                    const section = anchor.closest('section, [role=region]');
                    const label = section?.getAttribute('aria-label') ||
                        section?.querySelector('h2, h3, [role=heading]')?.textContent || '';
                    if (/suggested|recommended|for you/i.test(label)) continue;
                } else {
                    const match = /^\/(?:([\w.]+)\/)?reels?\/([\w-]+)\/?$/i.exec(link.pathname);
                    if (!match || (match[1] && match[1].toLowerCase() !== name)) continue;
                    code = match[2];
                }
                const descriptions = [anchor.getAttribute('title'), anchor.getAttribute('aria-label'),
                    anchor.querySelector('img')?.alt];
                const stamp = anchor.querySelector('time[datetime]')?.getAttribute('datetime');
                const upload_date = stamp?.match(/^([0-9]{4}-[0-9]{2}-[0-9]{2})(?:T|$)/)?.[1]?.replaceAll('-', '');
                const duration = anchor.querySelector('video')?.duration;
                reels.push({ code, descriptions, upload_date,
                    duration: Number.isFinite(duration) && duration > 0 ? duration : undefined });
            }
            const tabMatches = pageId
                ? (current.searchParams.get('id') === pageId || currentPath.split('/').includes(pageId)) &&
                    (current.searchParams.get('sk') === 'reels_tab' || currentPath.endsWith('/reels'))
                : currentPath === `/${name}/reels` ||
                    (facebook && currentPath === `/${name}` && current.searchParams.get('sk') === 'reels_tab');
            return {
                sameSite: current.hostname === domain || current.hostname === 'www.' + domain,
                tabMatches,
                pageName,
                reels,
                loginOffered: Boolean(area?.querySelector(facebook ? 'a[href^="/login"]' : 'a[href^="/accounts/login/"]')),
                signIn: /^\/(?:login|accounts\/login|challenge|checkpoint|two_factor)\b/i.test(currentPath) ||
                    Boolean(document.querySelector('input[type=password]')),
                height: root.scrollHeight,
                position: root.scrollTop,
                atBottom: root.scrollTop + root.clientHeight >= root.scrollHeight - 8,
                loading: Boolean(area?.querySelector('[role=progressbar], svg[aria-label="Loading..."]'))
            };
        }, platform);

        if (!state.sameSite) throw new Error(`The browser left ${platform.label}.`);
        if (state.signIn || (state.reels.length === 0 && state.loginOffered)) return false;
        if (!state.tabMatches) throw new Error(`${platform.label} redirected away from the requested Reels tab.`);

        const previousCount = seen.size;
        const pageName = state.pageName && !/^(?:facebook|instagram|reels?|videos?|posts?)$/i.test(state.pageName)
            ? state.pageName : platform.name || platform.pageId;
        const normalize = value => (value || '').replace(/\s+/g, ' ').trim();
        const titleKey = value => normalize(value).toLowerCase();
        const profileLabels = new Set([pageName, platform.name, platform.pageId].map(titleKey));
        for (const { code, descriptions, upload_date, duration } of state.reels) {
            if (seen.has(code)) continue;
            seen.add(code);
            const title = descriptions.map(value => normalize(value).slice(0, 180)).find(value => {
                const key = titleKey(value);
                return key && !profileLabels.has(key.replace(/^@/, '')) && !usedTitles.has(key) &&
                    !/^(?:(?:open|watch|play|view) )?(?:reels?(?: tile)?|videos?|thumbnail)(?: preview)?[.!]?$/i.test(value);
            });
            if (title) usedTitles.add(titleKey(title));
            process.stdout.write(JSON.stringify({
                id: code, upload_date, duration,
                title, page_name: pageName,
                url: `https://www.${platform.domain}/reel/${code}/`
            }) + '\n');
        }
        const unchanged = previousCount === seen.size && previousHeight === state.height && previousPosition === state.position;
        idle = unchanged ? idle + 1 : 0;
        previousHeight = state.height;
        previousPosition = state.position;
        if (state.atBottom && !state.loading && idle >= 5 && state.reels.length > 0) return true;
        if (idle >= 12) {
            throw new Error(seen.size ? 'The Reels grid stopped responding before reaching the bottom.'
                : `${platform.label} showed no Reel links. Check the profile and sign-in state in Chrome.`);
        }
        await page.mouse.wheel(0, 1050);
        await page.waitForTimeout(state.atBottom ? 1800 : 850);
    }
}

async function run() {
    const clear = url === '--clear-session';
    const check = url === '--check-session';
    const login = url === '--sign-in';
    const sessionCommand = clear || check || login;
    const target = new URL(sessionCommand ? process.argv[4] : url);
    const domain = target.hostname.replace(/^www\./, '');
    const platforms = {
        'instagram.com': { label: 'Instagram', login: 'https://www.instagram.com/accounts/login/', session: ['sessionid'] },
        'facebook.com': { label: 'Facebook', login: 'https://www.facebook.com/login/', session: ['c_user', 'xs'] }
    };
    const site = platforms[domain];
    const path = target.pathname.toLowerCase();
    const name = /^\/([\w.]+)\/reels\/$/.exec(path)?.[1];
    const pageId = domain === 'facebook.com' && path === '/profile.php' ? target.searchParams.get('id') : null;
    if (!site || !profileDirectory || target.protocol !== 'https:' || (!sessionCommand && !name && !/^\d+$/.test(pageId || ''))) {
        throw new Error('Enter a valid Instagram or Facebook profile or Reels tab URL.');
    }
    const platform = { ...site, domain, name, pageId };
    async function withBrowser(headless, action) {
        let context;
        try {
            context = await chromium.launchPersistentContext(profileDirectory, { channel: 'chrome', headless });
        } catch {
            throw new Error(`Could not open the ${platform.label} browser. Make sure Chrome is installed and close any other window using the Snatchr ${platform.label} profile.`);
        }
        try {
            return await action(context, context.pages()[0] || await context.newPage());
        } catch (error) {
            if (context.pages().length === 0) throw new Error(`The ${platform.label} browser window was closed.`);
            throw error;
        } finally {
            await context.close();
        }
    }

    if (clear) {
        await withBrowser(true, async (context, page) => {
            const devtools = await context.newCDPSession(page);
            for (const host of [domain, 'www.' + domain, 'm.' + domain]) {
                await devtools.send('Storage.clearDataForOrigin', {
                    origin: 'https://' + host, storageTypes: 'all'
                });
            }
            await context.clearCookies();
            if ((await context.cookies()).length) throw new Error('Chrome still reports saved cookies after clearing.');
        });
        return;
    }

    async function signedIn(context) {
        const cookies = await context.cookies(target.origin);
        return site.session.every(name => cookies.some(cookie => cookie.name === name));
    }

    if (check) {
        const result = await withBrowser(true, async (context, page) => {
            if (!await signedIn(context)) return 'signed-out';
            const response = await page.goto(target.origin, { waitUntil: 'domcontentloaded', timeout: 15000 });
            const location = new URL(page.url());
            if (/^\/(?:login|accounts\/login|challenge|checkpoint|two_factor)\b/i.test(location.pathname) ||
                await page.locator('input[type=password]:visible').count() || !await signedIn(context))
                return 'signed-out';
            return response?.ok() && location.hostname.replace(/^www\./, '') === domain ? 'signed-in' : 'unknown';
        });
        process.stdout.write(result + '\n');
        return;
    }

    const signIn = () => withBrowser(false, async (context, page) => {
        await page.goto(!login && await signedIn(context) ? url : site.login, { waitUntil: 'domcontentloaded', timeout: 45000 });
        const deadline = Date.now() + 180000;
        while (Date.now() < deadline) {
            const authPath = /^\/(?:login|accounts\/login|challenge|checkpoint|two_factor)\b/i;
            if (!authPath.test(new URL(page.url()).pathname) && await signedIn(context) &&
                await page.locator('input[type=password]:visible').count() === 0) return;
            await page.waitForTimeout(1250);
        }
        throw new Error(`${platform.label} sign-in timed out. ${login ? 'Select Sign in' : 'Start a new scan'} to try again.`);
    });
    if (login) {
        await signIn();
        return;
    }

    const seen = new Set();
    const usedTitles = new Set();
    const scanInBackground = () => withBrowser(true, async (context, page) =>
        await signedIn(context) && await scan(page, platform, seen, usedTitles));
    if (await scanInBackground()) return;

    status(`Sign in to ${platform.label} or finish verification in the Chrome window…`);
    await signIn();
    status(`Scanning ${platform.label} in the background…`);
    if (!await scanInBackground()) throw new Error(`${platform.label} still requires sign-in or verification.`);
}

run().then(() => {
    process.stdout.write('', () => process.exit(0));
}, error => {
    process.stderr.write(`ERROR: ${error.message.split('\n')[0]}\n`, () => process.exit(1));
});
