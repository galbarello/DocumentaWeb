const SHELL_CACHE = 'documenta-gatepass-shell-v2';
const DATA_CACHE = 'documenta-gatepass-data-v1';

const PRECACHE_URLS = [
    '/',
    '/gate/scan',
    '/contractor/wallet',
    '/host/reviews',
    '/app.css',
    '/manifest.webmanifest',
    '/js/gp-indexeddb.js',
    '/js/gp-crypto.js',
    '/js/gp-offline-ui.js',
    '/js/qr-scanner.js',
    '/js/gp-install.js',
    '/icons/gatepass-icon.svg',
    '/icons/icon-192.png',
    '/icons/icon-512.png',
    '/icons/apple-touch-icon.png'
];

const APP_CSS_REGEX = /\/app(\.[^.]+)?\.css$/;
const QR_SCANNER_JS_REGEX = /\/js\/qr-scanner(\.[^.]+)?\.js$/;
const ICON_PATH_REGEX = /^\/icons\//;
const MANIFEST_PATH_REGEX = /^\/manifest\.webmanifest$/;
const REVOCATIONS_API_REGEX = /^\/api\/v1\/tenants\/[^/]+\/gate\/revocations$/;
const SUBJECT_QR_API_REGEX = /^\/api\/v1\/tenants\/[^/]+\/(workers|equipment)\/[^/]+\/qr(\.(svg|png))?$/;

function isCacheableBasicResponse(response) {
    return Boolean(response && response.ok && !response.redirected && response.type === 'basic');
}

function isCacheableDataResponse(response) {
    return Boolean(response && response.ok && !response.redirected);
}

function isStaticAssetPath(pathname) {
    if (pathname.startsWith('/_blazor') || pathname.startsWith('/_framework')) {
        return false;
    }

    return APP_CSS_REGEX.test(pathname)
        || QR_SCANNER_JS_REGEX.test(pathname)
        || ICON_PATH_REGEX.test(pathname)
        || MANIFEST_PATH_REGEX.test(pathname)
        || pathname.endsWith('.css')
        || pathname.endsWith('.js');
}

function isOfflineDataPath(pathname) {
    return pathname.startsWith('/.well-known/gate-jwks/')
        || REVOCATIONS_API_REGEX.test(pathname)
        || SUBJECT_QR_API_REGEX.test(pathname);
}

function isShellNavigationPath(pathname) {
    return pathname === '/'
        || pathname === '/gate/scan'
        || pathname === '/contractor/wallet'
        || pathname === '/host/reviews';
}

self.addEventListener('message', (event) => {
    if (event.data && event.data.type === 'SKIP_WAITING') {
        self.skipWaiting();
    }
});

self.addEventListener('install', (event) => {
    event.waitUntil((async () => {
        const cache = await caches.open(SHELL_CACHE);
        await Promise.allSettled(
            PRECACHE_URLS.map(async (url) => {
                try {
                    const response = await fetch(new Request(url, { credentials: 'same-origin' }));
                    if (isCacheableBasicResponse(response)) {
                        await cache.put(url, response.clone());
                    }
                } catch {
                    // Resilient precache: ignore transient/offline fetch failures during install
                }
            })
        );
        await self.skipWaiting();
    })());
});

self.addEventListener('activate', (event) => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(
            keys
                .filter((key) => key !== SHELL_CACHE && key !== DATA_CACHE)
                .map((key) => caches.delete(key))
        );
        await self.clients.claim();
    })());
});

async function handleStaticAsset(request, pathname) {
    const cache = await caches.open(SHELL_CACHE);
    const cached = await cache.match(request);

    const networkPromise = fetch(request)
        .then(async (response) => {
            if (isCacheableBasicResponse(response)) {
                await cache.put(request, response.clone());
                if (APP_CSS_REGEX.test(pathname)) {
                    await cache.put('/app.css', response.clone());
                } else if (QR_SCANNER_JS_REGEX.test(pathname)) {
                    await cache.put('/js/qr-scanner.js', response.clone());
                }
            }
            return response;
        })
        .catch(() => null);

    if (cached) {
        return cached;
    }

    const networkResponse = await networkPromise;
    if (networkResponse) {
        return networkResponse;
    }

    if (APP_CSS_REGEX.test(pathname)) {
        const fallbackCss = await cache.match('/app.css');
        if (fallbackCss) {
            return fallbackCss;
        }
    }

    if (QR_SCANNER_JS_REGEX.test(pathname)) {
        const fallbackJs = await cache.match('/js/qr-scanner.js');
        if (fallbackJs) {
            return fallbackJs;
        }
    }

    return new Response('', { status: 504, statusText: 'Offline static asset unavailable' });
}

async function handleNetworkFirstData(request) {
    const cache = await caches.open(DATA_CACHE);
    try {
        const response = await fetch(request);
        if (isCacheableDataResponse(response)) {
            await cache.put(request, response.clone());
        }
        return response;
    } catch {
        const cached = await cache.match(request);
        if (cached) {
            return cached;
        }
        return new Response(
            JSON.stringify({ error: 'Offline and no cached GatePass snapshot available.' }),
            { status: 503, headers: { 'Content-Type': 'application/json' } }
        );
    }
}

async function handleNavigation(request, pathname) {
    const cache = await caches.open(SHELL_CACHE);
    try {
        const response = await fetch(request);
        if (isCacheableBasicResponse(response) && isShellNavigationPath(pathname)) {
            await cache.put(pathname, response.clone());
        }
        return response;
    } catch {
        const exactMatch = await cache.match(request) || await cache.match(pathname);
        if (exactMatch) {
            return exactMatch;
        }

        if (pathname.startsWith('/gate/scan')) {
            const gateFallback = await cache.match('/gate/scan');
            if (gateFallback) {
                return gateFallback;
            }
        }

        if (pathname.startsWith('/contractor/wallet')) {
            const walletFallback = await cache.match('/contractor/wallet');
            if (walletFallback) {
                return walletFallback;
            }
        }

        const rootFallback = await cache.match('/');
        if (rootFallback) {
            return rootFallback;
        }

        return new Response('Offline', { status: 503, headers: { 'Content-Type': 'text/plain' } });
    }
}

self.addEventListener('fetch', (event) => {
    const request = event.request;
    if (request.method !== 'GET') {
        return;
    }

    const url = new URL(request.url);
    if (url.origin !== self.location.origin) {
        return;
    }

    const pathname = url.pathname;
    if (pathname.startsWith('/_blazor') || pathname.startsWith('/_framework')) {
        return;
    }

    if (isOfflineDataPath(pathname)) {
        event.respondWith(handleNetworkFirstData(request));
        return;
    }

    if (isStaticAssetPath(pathname)) {
        event.respondWith(handleStaticAsset(request, pathname));
        return;
    }

    if (request.mode === 'navigate' && isShellNavigationPath(pathname)) {
        event.respondWith(handleNavigation(request, pathname));
    }
});
