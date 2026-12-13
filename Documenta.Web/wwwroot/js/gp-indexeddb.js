(function () {
    'use strict';

    var gp = window.__documentaGpInternal = window.__documentaGpInternal || {};
    var DB_NAME = 'documenta-gatepass-db';
    var DB_VERSION = 1;
    var KV_STORE = 'kv';
    var QUEUE_STORE = 'scanQueue';
    var syncInFlightByTenant = Object.create(null);

    function normalizeTenantId(tenantId) {
        return String(tenantId || '').trim().toLowerCase();
    }

    function openDb() {
        return new Promise(function (resolve, reject) {
            if (!('indexedDB' in window)) {
                reject(new Error('IndexedDB is not supported in this browser.'));
                return;
            }
            var request = window.indexedDB.open(DB_NAME, DB_VERSION);
            request.onupgradeneeded = function (event) {
                var db = event.target.result;
                if (!db.objectStoreNames.contains(KV_STORE)) {
                    db.createObjectStore(KV_STORE, { keyPath: 'key' });
                }
                if (!db.objectStoreNames.contains(QUEUE_STORE)) {
                    db.createObjectStore(QUEUE_STORE, { keyPath: 'scanId' });
                }
            };
            request.onsuccess = function (event) {
                resolve(event.target.result);
            };
            request.onerror = function (event) {
                reject(event.target.error || new Error('Failed to open IndexedDB.'));
            };
        });
    }

    function kvPut(key, value) {
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(KV_STORE, 'readwrite');
                var store = tx.objectStore(KV_STORE);
                store.put({
                    key: key,
                    value: value,
                    updatedAtUtc: new Date().toISOString()
                });
                tx.oncomplete = function () {
                    db.close();
                    resolve();
                };
                tx.onerror = function (event) {
                    db.close();
                    reject(event.target.error || new Error('IndexedDB kvPut failed.'));
                };
            });
        });
    }

    function kvGet(key) {
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(KV_STORE, 'readonly');
                var store = tx.objectStore(KV_STORE);
                var req = store.get(key);
                req.onsuccess = function () {
                    resolve(req.result ? req.result.value : null);
                };
                req.onerror = function (event) {
                    reject(event.target.error || new Error('IndexedDB kvGet failed.'));
                };
                tx.oncomplete = function () {
                    db.close();
                };
            });
        });
    }

    function kvGetByPrefix(prefix) {
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(KV_STORE, 'readonly');
                var store = tx.objectStore(KV_STORE);
                var req = store.getAll();
                req.onsuccess = function () {
                    var all = req.result || [];
                    var matches = [];
                    for (var i = 0; i < all.length; i++) {
                        if (all[i] && typeof all[i].key === 'string' && all[i].key.indexOf(prefix) === 0) {
                            matches.push(all[i]);
                        }
                    }
                    resolve(matches);
                };
                req.onerror = function (event) {
                    reject(event.target.error || new Error('IndexedDB kvGetByPrefix failed.'));
                };
                tx.oncomplete = function () {
                    db.close();
                };
            });
        });
    }

    function queuePut(record) {
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(QUEUE_STORE, 'readwrite');
                tx.objectStore(QUEUE_STORE).put(record);
                tx.oncomplete = function () {
                    db.close();
                    resolve();
                };
                tx.onerror = function (event) {
                    db.close();
                    reject(event.target.error || new Error('IndexedDB queuePut failed.'));
                };
            });
        });
    }

    function queueGetAllForTenant(tenantId) {
        var tid = normalizeTenantId(tenantId);
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(QUEUE_STORE, 'readonly');
                var req = tx.objectStore(QUEUE_STORE).getAll();
                req.onsuccess = function () {
                    var rows = req.result || [];
                    var filtered = [];
                    for (var i = 0; i < rows.length; i++) {
                        if (rows[i] && normalizeTenantId(rows[i].tenantId) === tid) {
                            filtered.push(rows[i]);
                        }
                    }
                    filtered.sort(function (a, b) {
                        return String(a.scannedAtUtc || '').localeCompare(String(b.scannedAtUtc || ''));
                    });
                    resolve(filtered);
                };
                req.onerror = function (event) {
                    reject(event.target.error || new Error('IndexedDB queueGetAll failed.'));
                };
                tx.oncomplete = function () {
                    db.close();
                };
            });
        });
    }

    function queueDeleteIds(scanIds) {
        if (!scanIds || scanIds.length === 0) {
            return Promise.resolve();
        }
        return openDb().then(function (db) {
            return new Promise(function (resolve, reject) {
                var tx = db.transaction(QUEUE_STORE, 'readwrite');
                var store = tx.objectStore(QUEUE_STORE);
                for (var i = 0; i < scanIds.length; i++) {
                    store.delete(scanIds[i]);
                }
                tx.oncomplete = function () {
                    db.close();
                    resolve();
                };
                tx.onerror = function (event) {
                    db.close();
                    reject(event.target.error || new Error('IndexedDB queueDeleteIds failed.'));
                };
            });
        });
    }

    function createUuid() {
        if (window.crypto && typeof window.crypto.randomUUID === 'function') {
            return window.crypto.randomUUID();
        }
        var bytes = new Uint8Array(16);
        window.crypto.getRandomValues(bytes);
        bytes[6] = (bytes[6] & 0x0f) | 0x40;
        bytes[8] = (bytes[8] & 0x3f) | 0x80;
        var all = [];
        for (var i = 0; i < 16; i++) {
            all.push((bytes[i] < 16 ? '0' : '') + bytes[i].toString(16));
        }
        return (
            all.slice(0, 4).join('') + '-' +
            all.slice(4, 6).join('') + '-' +
            all.slice(6, 8).join('') + '-' +
            all.slice(8, 10).join('') + '-' +
            all.slice(10, 16).join('')
        );
    }

    async function readJsonFromCacheStorage(urlPath) {
        if (!('caches' in window)) {
            return null;
        }
        try {
            var match = await window.caches.match(urlPath);
            if (match && match.ok) {
                return await match.json();
            }
        } catch {
            // Ignore cache read failure
        }
        return null;
    }

    async function getJwksForTenant(tid) {
        var fromDb = await kvGet('jwks:' + tid);
        if (fromDb && Array.isArray(fromDb.keys)) {
            return fromDb;
        }
        var fromCache = await readJsonFromCacheStorage('/.well-known/gate-jwks/' + encodeURIComponent(tid));
        if (fromCache && Array.isArray(fromCache.keys)) {
            await kvPut('jwks:' + tid, fromCache);
            return fromCache;
        }
        return null;
    }

    async function getRevocationsForTenant(tid) {
        var fromDb = await kvGet('revocations:' + tid);
        if (fromDb && (Array.isArray(fromDb.allSubjects) || Array.isArray(fromDb.revokedOrInactive))) {
            return fromDb;
        }
        var fromCache = await readJsonFromCacheStorage('/api/v1/tenants/' + encodeURIComponent(tid) + '/gate/revocations');
        if (fromCache && (Array.isArray(fromCache.allSubjects) || Array.isArray(fromCache.revokedOrInactive))) {
            await kvPut('revocations:' + tid, fromCache);
            return fromCache;
        }
        return null;
    }

    async function refreshOfflineCache(tenantId) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            throw new Error('Tenant ID is required to refresh offline cache.');
        }

        var jwksUrl = '/.well-known/gate-jwks/' + encodeURIComponent(tid);
        var revUrl = '/api/v1/tenants/' + encodeURIComponent(tid) + '/gate/revocations';

        var responses = await Promise.all([
            fetch(jwksUrl, { credentials: 'same-origin' }),
            fetch(revUrl, { credentials: 'same-origin' })
        ]);

        var jwksResp = responses[0];
        var revResp = responses[1];

        if (!jwksResp.ok) {
            throw new Error('Failed to fetch JWKS (HTTP ' + jwksResp.status + ').');
        }
        if (!revResp.ok) {
            throw new Error('Failed to fetch revocations snapshot (HTTP ' + revResp.status + ').');
        }

        var jwks = await jwksResp.json();
        var revocations = await revResp.json();

        await kvPut('jwks:' + tid, jwks);
        await kvPut('revocations:' + tid, revocations);
        await kvPut('meta:lastTenantId', tid);
        offlineControllerState.tenantId = tid;

        var keyCount = Array.isArray(jwks.keys) ? jwks.keys.length : 0;
        var subjectCount = Array.isArray(revocations.allSubjects) ? revocations.allSubjects.length : 0;
        var revokedCount = Array.isArray(revocations.revokedOrInactive) ? revocations.revokedOrInactive.length : 0;

        return {
            keyCount: keyCount,
            subjectCount: subjectCount,
            revokedCount: revokedCount,
            cachedAtUtc: revocations.generatedAtUtc || new Date().toISOString()
        };
    }

    async function cacheContractorBadge(tenantId, subjectId, badgePayload) {
        var tid = normalizeTenantId(tenantId);
        var sid = String(subjectId || '').trim().toLowerCase();
        if (!tid || !sid) {
            return false;
        }
        var record = {
            tenantId: tid,
            subjectId: sid,
            payload: badgePayload,
            cachedAtUtc: new Date().toISOString()
        };
        await kvPut('badge:' + tid + ':' + sid, record);
        await kvPut('badgeLatest:' + tid, record);
        await kvPut('meta:lastTenantId', tid);
        return true;
    }

    async function getCachedBadge(tenantId, subjectId) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            return null;
        }
        var sid = String(subjectId || '').trim().toLowerCase();
        if (sid) {
            var exact = await kvGet('badge:' + tid + ':' + sid);
            if (exact && exact.payload) {
                return exact.payload;
            }
        }
        var latest = await kvGet('badgeLatest:' + tid);
        if (latest && latest.payload) {
            return latest.payload;
        }
        var byPrefix = await kvGetByPrefix('badge:' + tid + ':');
        if (byPrefix.length > 0 && byPrefix[0].value && byPrefix[0].value.payload) {
            return byPrefix[0].value.payload;
        }
        return null;
    }

    async function queueOfflineScan(tenantId, scanItem) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            throw new Error('Tenant ID is required to queue an offline scan.');
        }

        var item = scanItem || {};
        var record = {
            scanId: item.scanId || createUuid(),
            tenantId: tid,
            token: String(item.token || '').trim(),
            siteId: String(item.siteId || 'plant-north').trim().toLowerCase(),
            gateId: String(item.gateId || 'gate-n1').trim(),
            direction: Number(item.direction) === 1 ? 1 : 0,
            scannedAtUtc: item.scannedAtUtc || new Date().toISOString(),
            offlineOutcome: String(item.offlineOutcome || 'DENIED').toUpperCase(),
            offlineReason: item.offlineReason || null
        };

        await queuePut(record);
        await kvPut('meta:lastTenantId', tid);
        var pending = await queueGetAllForTenant(tid);
        return pending.length;
    }

    async function getPendingScans(tenantId) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            return [];
        }
        return await queueGetAllForTenant(tid);
    }

    async function getPendingScanCount(tenantId) {
        var list = await getPendingScans(tenantId);
        return list.length;
    }

    async function syncOfflineScans(tenantId) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            throw new Error('Tenant ID is required to sync offline scans.');
        }

        if (syncInFlightByTenant[tid]) {
            return syncInFlightByTenant[tid];
        }

        var syncPromise = (async function () {
            try {
                var pending = await queueGetAllForTenant(tid);
                if (pending.length === 0) {
                    return {
                        tenantId: tid,
                        totalSubmitted: 0,
                        syncedCount: 0,
                        duplicateCount: 0,
                        discrepancyCount: 0,
                        results: []
                    };
                }

                var payload = {
                    scans: pending.map(function (item) {
                        return {
                            scanId: item.scanId,
                            token: item.token,
                            siteId: item.siteId,
                            gateId: item.gateId,
                            direction: Number(item.direction) === 1 ? 1 : 0,
                            scannedAtUtc: item.scannedAtUtc,
                            offlineOutcome: item.offlineOutcome,
                            offlineReason: item.offlineReason || null
                        };
                    })
                };

                var response = await fetch('/api/v1/tenants/' + encodeURIComponent(tid) + '/gate/scans/sync', {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: {
                        'Content-Type': 'application/json'
                    },
                    body: JSON.stringify(payload)
                });

                if (!response.ok) {
                    var errBody = '';
                    try {
                        errBody = await response.text();
                    } catch {
                        errBody = '';
                    }
                    throw new Error('Offline scan sync failed (HTTP ' + response.status + ')' + (errBody ? ': ' + errBody : '.'));
                }

                var data = await response.json();
                var idsToDelete = [];
                var results = Array.isArray(data.results) ? data.results : [];
                for (var i = 0; i < results.length; i++) {
                    var res = results[i];
                    if (res && res.scanId && (res.syncStatus === 'Synced' || res.syncStatus === 'Duplicate')) {
                        idsToDelete.push(res.scanId);
                    }
                }

                await queueDeleteIds(idsToDelete);
                return data;
            } finally {
                delete syncInFlightByTenant[tid];
            }
        })();

        syncInFlightByTenant[tid] = syncPromise;
        return syncPromise;
    }


    gp.normalizeTenantId = normalizeTenantId;
    gp.kvPut = kvPut;
    gp.kvGet = kvGet;
    gp.kvGetByPrefix = kvGetByPrefix;
    gp.createUuid = createUuid;
    gp.getJwksForTenant = getJwksForTenant;
    gp.getRevocationsForTenant = getRevocationsForTenant;
    gp.refreshOfflineCache = refreshOfflineCache;
    gp.cacheContractorBadge = cacheContractorBadge;
    gp.getCachedBadge = getCachedBadge;
    gp.queueOfflineScan = queueOfflineScan;
    gp.getPendingScans = getPendingScans;
    gp.getPendingScanCount = getPendingScanCount;
    gp.syncOfflineScans = syncOfflineScans;
})();
