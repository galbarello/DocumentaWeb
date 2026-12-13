(function () {
    'use strict';

    var gp = window.__documentaGpInternal = window.__documentaGpInternal || {};
    gp.connectivityDotNetRefs = gp.connectivityDotNetRefs || [];
    var connectivityDotNetRefs = gp.connectivityDotNetRefs;
    var offlineControllerState = {
        tenantId: null,
        gateDirection: 0,
        initialized: false,
        observerStarted: false
    };
    function normalizeTenantId(tid) { return gp.normalizeTenantId(tid); }
    function createUuid() { return gp.createUuid(); }
    function kvGetByPrefix(p) { return gp.kvGetByPrefix(p); }
    function getCachedBadge(tid, sub) { return gp.getCachedBadge(tid, sub); }
    function getPendingScanCount(tid) { return gp.getPendingScanCount(tid); }
    function verifyTokenOffline(tid, tok) { return gp.verifyTokenOffline(tid, tok); }
    function queueOfflineScan(tid, item) { return gp.queueOfflineScan(tid, item); }
    function syncOfflineScans(tid) { return gp.syncOfflineScans(tid); }
    function refreshOfflineCache(tid) { return gp.refreshOfflineCache(tid); }

    function isBlazorDisconnected() {
        if (!navigator.onLine) {
            return true;
        }
        var modal = document.getElementById('components-reconnect-modal');
        if (modal && modal.classList) {
            if (
                modal.classList.contains('components-reconnect-show') ||
                modal.classList.contains('components-reconnect-failed') ||
                modal.classList.contains('components-reconnect-rejected')
            ) {
                return true;
            }
            var style = window.getComputedStyle ? window.getComputedStyle(modal) : null;
            if (style && style.display !== 'none' && modal.classList.contains('components-reconnect-show')) {
                return true;
            }
        }
        return false;
    }

    function updateOfflineClass() {
        var offline = isBlazorDisconnected();
        if (document.documentElement) {
            document.documentElement.classList.toggle('gp-offline', offline);
        }
        return offline;
    }

    async function resolveControllerTenantId(explicitTenantId) {
        if (explicitTenantId) {
            var norm = normalizeTenantId(explicitTenantId);
            offlineControllerState.tenantId = norm;
            return norm;
        }
        var gateRoot = document.querySelector('[data-gp-offline-controller="gate-scan"]');
        var gateTid = gateRoot ? (gateRoot.getAttribute('data-gp-tenant-id') || gateRoot.getAttribute('data-tenant-id')) : null;
        if (gateTid) {
            return normalizeTenantId(gateTid);
        }
        var walletRoot = document.querySelector('[data-gp-offline-controller="contractor-wallet"]');
        var walletTid = walletRoot ? (walletRoot.getAttribute('data-gp-tenant-id') || walletRoot.getAttribute('data-tenant-id')) : null;
        if (walletTid) {
            return normalizeTenantId(walletTid);
        }
        if (offlineControllerState.tenantId) {
            return offlineControllerState.tenantId;
        }
        try {
            var last = await kvGet('meta:lastTenantId');
            if (last) {
                return normalizeTenantId(last);
            }
        } catch {
            // Ignore IndexedDB lookup failure
        }
        return 'acme-plant';
    }

    async function updatePendingCounterDom(tenantId) {
        var badge = document.getElementById('gate-pending-count');
        if (!badge) {
            return 0;
        }
        try {
            var count = await getPendingScanCount(tenantId);
            badge.textContent = String(count);
            return count;
        } catch {
            return 0;
        }
    }

    function renderOfflineVerdictDom(result, direction, siteId, gateId) {
        var host = document.getElementById('gate-verdict-host');
        if (!host) {
            return;
        }
        while (host.firstChild) {
            host.removeChild(host.firstChild);
        }

        var card = document.createElement('div');
        card.className = 'verdict-card ' + (result.isGranted ? 'verdict-granted' : 'verdict-denied');

        var header = document.createElement('div');
        header.className = 'verdict-header';

        var status = document.createElement('div');
        status.className = 'verdict-status';
        status.textContent = result.outcome;
        header.appendChild(status);

        var pill = document.createElement('span');
        pill.className = 'badge badge-draft';
        pill.textContent = 'Offline ES256 Verified';
        header.appendChild(pill);
        card.appendChild(header);

        var subject = document.createElement('div');
        subject.className = 'verdict-subject';
        subject.textContent = (result.subjectLabel || 'Unknown') +
            (result.contractorOrgId ? ' (' + result.contractorOrgId + ')' : '');
        card.appendChild(subject);

        var meta = document.createElement('div');
        meta.className = 'verdict-meta';
        meta.textContent = 'Site: ' + siteId + ' | Gate: ' + gateId +
            ' | Direction: ' + (direction === 1 ? 'Exit' : 'Entry') +
            ' | Badge v' + String(result.badgeVersion || 0);
        card.appendChild(meta);

        if (Array.isArray(result.deficiencies) && result.deficiencies.length > 0) {
            var list = document.createElement('ul');
            list.className = 'verdict-deficiencies';
            for (var i = 0; i < result.deficiencies.length; i++) {
                var def = result.deficiencies[i];
                var li = document.createElement('li');
                li.textContent = '[' + (def.ruleCode || 'DENIED') + '] ' + (def.reason || 'Access denied.');
                list.appendChild(li);
            }
            card.appendChild(list);
        }

        host.appendChild(card);
    }

    function renderOfflineSyncMessage(message, isError) {
        var host = document.getElementById('gate-verdict-host');
        if (!host) {
            return;
        }
        var banner = document.createElement('div');
        banner.className = 'alert ' + (isError ? 'alert-error' : 'alert-success');
        banner.textContent = message;
        host.insertBefore(banner, host.firstChild);
    }

    function setDirectionButtonsUi(dirEntry, dirExit, direction) {
        var isExit = direction === 1;
        if (dirEntry) {
            dirEntry.classList.toggle('active', !isExit);
            dirEntry.classList.toggle('btn-primary', !isExit);
            dirEntry.setAttribute('aria-pressed', isExit ? 'false' : 'true');
        }
        if (dirExit) {
            dirExit.classList.toggle('active', isExit);
            dirExit.classList.toggle('btn-primary', isExit);
            dirExit.setAttribute('aria-pressed', isExit ? 'true' : 'false');
        }
    }

    function bindGateScanOfflineFallback() {
        var root = document.querySelector('[data-gp-offline-controller="gate-scan"]');
        if (!root) {
            return;
        }

        var siteInput = document.getElementById('gate-site-input');
        if (siteInput && siteInput.getAttribute('data-gp-bound') !== 'true') {
            siteInput.setAttribute('data-gp-bound', 'true');
        }

        var gateInput = document.getElementById('gate-gate-input');
        if (gateInput && gateInput.getAttribute('data-gp-bound') !== 'true') {
            gateInput.setAttribute('data-gp-bound', 'true');
        }

        var dirEntry = document.getElementById('gate-dir-entry');
        var dirExit = document.getElementById('gate-dir-exit');
        if (dirExit && (
            dirExit.classList.contains('active') ||
            dirExit.classList.contains('btn-primary') ||
            dirExit.getAttribute('aria-pressed') === 'true'
        )) {
            offlineControllerState.gateDirection = 1;
        } else {
            offlineControllerState.gateDirection = 0;
        }

        if (dirEntry && dirEntry.getAttribute('data-gp-bound') !== 'true') {
            dirEntry.setAttribute('data-gp-bound', 'true');
            dirEntry.addEventListener('click', function () {
                if (!isBlazorDisconnected()) {
                    return;
                }
                offlineControllerState.gateDirection = 0;
                setDirectionButtonsUi(
                    document.getElementById('gate-dir-entry'),
                    document.getElementById('gate-dir-exit'),
                    0
                );
            });
        }

        if (dirExit && dirExit.getAttribute('data-gp-bound') !== 'true') {
            dirExit.setAttribute('data-gp-bound', 'true');
            dirExit.addEventListener('click', function () {
                if (!isBlazorDisconnected()) {
                    return;
                }
                offlineControllerState.gateDirection = 1;
                setDirectionButtonsUi(
                    document.getElementById('gate-dir-entry'),
                    document.getElementById('gate-dir-exit'),
                    1
                );
            });
        }

        var verifyBtn = document.getElementById('gate-scan-verify-btn');
        if (verifyBtn && verifyBtn.getAttribute('data-gp-bound') !== 'true') {
            verifyBtn.setAttribute('data-gp-bound', 'true');
            verifyBtn.addEventListener('click', async function () {
                if (!isBlazorDisconnected()) {
                    return;
                }
                var tid = await resolveControllerTenantId();
                var tokenInput = document.getElementById('gate-scan-token-input');
                var currentSiteInput = document.getElementById('gate-site-input');
                var currentGateInput = document.getElementById('gate-gate-input');

                var token = tokenInput ? String(tokenInput.value || '').trim() : '';
                var siteId = currentSiteInput && currentSiteInput.value ? String(currentSiteInput.value).trim().toLowerCase() : 'plant-north';
                var gateId = currentGateInput && currentGateInput.value ? String(currentGateInput.value).trim() : 'gate-n1';
                var direction = offlineControllerState.gateDirection === 1 ? 1 : 0;

                var result = await verifyTokenOffline(tid, token);
                var reason = result.isGranted ? null : (result.errorCode || 'DENIED');
                await queueOfflineScan(tid, {
                    token: token,
                    siteId: siteId,
                    gateId: gateId,
                    direction: direction,
                    scannedAtUtc: new Date().toISOString(),
                    offlineOutcome: result.outcome,
                    offlineReason: reason
                });

                renderOfflineVerdictDom(result, direction, siteId, gateId);
                await updatePendingCounterDom(tid);
            });
        }

        var syncBtn = document.getElementById('gate-sync-now-btn');
        if (syncBtn) {
            if (navigator.onLine && isBlazorDisconnected()) {
                syncBtn.disabled = false;
            }
            if (syncBtn.getAttribute('data-gp-bound') !== 'true') {
                syncBtn.setAttribute('data-gp-bound', 'true');
                syncBtn.addEventListener('click', async function () {
                    if (!isBlazorDisconnected()) {
                        return;
                    }
                    var tid = await resolveControllerTenantId();
                    try {
                        var syncResult = await syncOfflineScans(tid);
                        await updatePendingCounterDom(tid);
                        renderOfflineSyncMessage(
                            'Synced ' + String(syncResult.syncedCount || 0) + ' scan(s), ' +
                            String(syncResult.duplicateCount || 0) + ' duplicate(s), ' +
                            String(syncResult.discrepancyCount || 0) + ' discrepancy(ies).',
                            false
                        );
                    } catch (err) {
                        renderOfflineSyncMessage(
                            err && err.message ? err.message : 'Unable to sync offline scans while disconnected.',
                            true
                        );
                    }
                });
            }
        }
    }

    async function hydrateContractorWalletOfflineFallback() {
        if (!isBlazorDisconnected()) {
            return;
        }
        var root = document.querySelector('[data-gp-offline-controller="contractor-wallet"]');
        var host = document.getElementById('wallet-offline-badge-host');
        if (!root || !host) {
            return;
        }

        var tid = await resolveControllerTenantId();
        var subjectId = root.getAttribute('data-gp-subject-id') || root.getAttribute('data-subject-id') || '';
        var cached = await getCachedBadge(tid, subjectId);
        if (!cached) {
            return;
        }

        while (host.firstChild) {
            host.removeChild(host.firstChild);
        }

        var card = document.createElement('div');
        card.className = 'qr-badge-card';

        var heading = document.createElement('div');
        heading.className = 'panel-header';
        var title = document.createElement('h3');
        title.className = 'panel-title';
        title.textContent = (cached.subjectLabel || 'Cached QR Access Badge') + ' (Offline Cache)';
        heading.appendChild(title);

        var badgePill = document.createElement('span');
        badgePill.className = 'badge badge-published';
        badgePill.textContent = 'Offline Ready';
        heading.appendChild(badgePill);
        card.appendChild(heading);

        if (cached.svgMarkup && typeof cached.svgMarkup === 'string') {
            var svgWrap = document.createElement('div');
            svgWrap.className = 'qr-svg-wrap';
            try {
                var parser = new DOMParser();
                var svgDoc = parser.parseFromString(cached.svgMarkup, 'image/svg+xml');
                var svgEl = svgDoc && svgDoc.documentElement;
                if (svgEl && svgEl.nodeName.toLowerCase() === 'svg') {
                    svgWrap.appendChild(document.importNode(svgEl, true));
                }
            } catch {
                // Ignore invalid cached SVG markup
            }
            card.appendChild(svgWrap);
        }

        var meta = document.createElement('div');
        meta.className = 'muted';
        meta.textContent = 'Org: ' + (cached.contractorOrgId || '') +
            ' | Badge v' + String(cached.badgeVersion || 1) +
            (cached.expiresAtUtc ? ' | Expires: ' + cached.expiresAtUtc : '');
        card.appendChild(meta);

        host.appendChild(card);
    }

    async function handleConnectivityChange() {
        updateOfflineClass();
        var online = Boolean(navigator.onLine);

        var blazorHandled = false;
        if (connectivityDotNetRefs.length > 0) {
            var outcomes = await Promise.allSettled(
                connectivityDotNetRefs.map(function (ref) {
                    if (ref && typeof ref.invokeMethodAsync === 'function') {
                        return ref.invokeMethodAsync('OnConnectivityChanged', online);
                    }
                    return Promise.reject(new Error('Invalid DotNetObjectReference'));
                })
            );
            for (var i = 0; i < outcomes.length; i++) {
                if (outcomes[i].status === 'fulfilled') {
                    blazorHandled = true;
                    break;
                }
            }
        }

        bindGateScanOfflineFallback();
        var tid = await resolveControllerTenantId();
        await updatePendingCounterDom(tid);

        if (online) {
            var syncBtn = document.getElementById('gate-sync-now-btn');
            if (syncBtn && isBlazorDisconnected()) {
                syncBtn.disabled = false;
            }
            if (!blazorHandled) {
                try {
                    var pendingCount = await getPendingScanCount(tid);
                    if (pendingCount > 0) {
                        await syncOfflineScans(tid);
                        await updatePendingCounterDom(tid);
                    }
                } catch {
                    // Keep queue intact if server is still unreachable
                }
            }
        } else {
            await hydrateContractorWalletOfflineFallback();
        }
    }

    function ensureReconnectModalObserver() {
        if (offlineControllerState.observerStarted || typeof MutationObserver === 'undefined') {
            return;
        }
        offlineControllerState.observerStarted = true;

        var target = document.body || document.documentElement;
        if (!target) {
            return;
        }

        var observer = new MutationObserver(function () {
            var wasOffline = document.documentElement.classList.contains('gp-offline');
            var nowOffline = updateOfflineClass();
            if (nowOffline) {
                bindGateScanOfflineFallback();
                if (!wasOffline) {
                    hydrateContractorWalletOfflineFallback().catch(function () { });
                }
            }
        });

        observer.observe(target, {
            childList: true,
            subtree: true,
            attributes: true,
            attributeFilter: ['class', 'style']
        });
    }

    function initOfflineController(tenantId) {
        if (tenantId) {
            offlineControllerState.tenantId = normalizeTenantId(tenantId);
            kvPut('meta:lastTenantId', offlineControllerState.tenantId).catch(function () { });
        }

        updateOfflineClass();
        ensureReconnectModalObserver();
        bindGateScanOfflineFallback();

        resolveControllerTenantId(tenantId).then(function (tid) {
            updatePendingCounterDom(tid);
            hydrateContractorWalletOfflineFallback().catch(function () { });
        }).catch(function () { });
    }


    gp.updateOfflineClass = updateOfflineClass;
    gp.ensureReconnectModalObserver = ensureReconnectModalObserver;
    gp.handleConnectivityChange = handleConnectivityChange;
    gp.initOfflineController = initOfflineController;
})();
