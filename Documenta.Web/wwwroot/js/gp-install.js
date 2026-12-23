(function () {
    const DISMISS_KEY = 'documenta-install-dismissed-until';
    let deferredPrompt = null;
    let swUpdateWaiting = null;
    let wakeLockSentinel = null;

    window.addEventListener('beforeinstallprompt', (e) => {
        e.preventDefault();
        deferredPrompt = e;
    });

    window.addEventListener('appinstalled', () => {
        deferredPrompt = null;
        try { localStorage.removeItem(DISMISS_KEY); } catch { }
    });

    if ('serviceWorker' in navigator) {
        navigator.serviceWorker.ready.then((reg) => {
            if (reg.waiting) {
                swUpdateWaiting = reg.waiting;
            }
            reg.addEventListener('updatefound', () => {
                const installing = reg.installing;
                if (!installing) return;
                installing.addEventListener('statechange', () => {
                    if (installing.state === 'installed' && navigator.serviceWorker.controller) {
                        swUpdateWaiting = installing;
                    }
                });
            });
        }).catch(() => { });
    }

    function isStandaloneMode() {
        return Boolean(
            (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches)
            || window.navigator.standalone === true
        );
    }

    function isDismissed() {
        try {
            const raw = localStorage.getItem(DISMISS_KEY);
            if (!raw) return false;
            return Number(raw) > Date.now();
        } catch {
            return false;
        }
    }

    window.documentaInstall = {
        getState: function () {
            const ua = navigator.userAgent || '';
            const isIos = /iPad|iPhone|iPod/.test(ua) && !window.MSStream;
            const isAndroid = /Android/i.test(ua);
            const isEmbeddedWebView = /WhatsApp|FBAN|FBAV|Instagram|Line\/|MicroMessenger/i.test(ua)
                || (isIos && !/Safari/i.test(ua) && /AppleWebKit/i.test(ua));
            return {
                isStandalone: isStandaloneMode(),
                isIos: isIos,
                isAndroid: isAndroid,
                isEmbeddedWebView: isEmbeddedWebView,
                canPromptNative: Boolean(deferredPrompt),
                hasUpdate: Boolean(swUpdateWaiting),
                isDismissed: isDismissed()
            };
        },
        promptInstall: async function () {
            if (!deferredPrompt) return 'unavailable';
            deferredPrompt.prompt();
            const choice = await deferredPrompt.userChoice;
            deferredPrompt = null;
            return choice && choice.outcome ? choice.outcome : 'dismissed';
        },
        copyCurrentUrl: async function () {
            try {
                if (navigator.clipboard && navigator.clipboard.writeText) {
                    await navigator.clipboard.writeText(window.location.href);
                    return true;
                }
            } catch { }
            return false;
        },
        dismiss: function (days) {
            try {
                const ms = (days || 7) * 24 * 60 * 60 * 1000;
                localStorage.setItem(DISMISS_KEY, String(Date.now() + ms));
            } catch { }
        },
        applyUpdate: function () {
            if (swUpdateWaiting) {
                swUpdateWaiting.postMessage({ type: 'SKIP_WAITING' });
            }
            window.location.reload();
        },
        requestWakeLock: async function () {
            try {
                if ('wakeLock' in navigator && !wakeLockSentinel) {
                    wakeLockSentinel = await navigator.wakeLock.request('screen');
                    return true;
                }
            } catch { }
            return false;
        }
    };
})();
