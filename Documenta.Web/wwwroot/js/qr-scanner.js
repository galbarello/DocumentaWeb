(function () {
    'use strict';

    var DB_NAME = 'documenta-gatepass-db';
    var DB_VERSION = 1;
    var KV_STORE = 'kv';
    var QUEUE_STORE = 'scanQueue';

    var activeCameras = Object.create(null);
    var connectivityDotNetRefs = [];
    var syncInFlightByTenant = Object.create(null);
    var offlineControllerState = {
        tenantId: null,
        gateDirection: 0,
        initialized: false,
        observerStarted: false
    };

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

    function base64UrlToUint8Array(base64Url) {
        var str = String(base64Url || '').replace(/-/g, '+').replace(/_/g, '/');
        while (str.length % 4 !== 0) {
            str += '=';
        }
        var binary = window.atob(str);
        var bytes = new Uint8Array(binary.length);
        for (var i = 0; i < binary.length; i++) {
            bytes[i] = binary.charCodeAt(i);
        }
        return bytes;
    }

    function decodeBase64UrlJson(base64Url) {
        var bytes = base64UrlToUint8Array(base64Url);
        var decoder = new TextDecoder('utf-8');
        var json = decoder.decode(bytes);
        return JSON.parse(json);
    }

    function asciiToUint8Array(text) {
        var bytes = new Uint8Array(text.length);
        for (var i = 0; i < text.length; i++) {
            bytes[i] = text.charCodeAt(i) & 0xff;
        }
        return bytes;
    }

    function bytesToHex(bytes, indices) {
        var out = '';
        for (var i = 0; i < indices.length; i++) {
            var b = bytes[indices[i]];
            out += (b < 16 ? '0' : '') + b.toString(16);
        }
        return out;
    }

    // Decodes .NET Guid.ToByteArray() mixed-endian 16-byte buffer into lowercase canonical GUID string
    function decodeDotNetGuidSub(sub) {
        if (typeof sub !== 'string') {
            return null;
        }
        var trimmed = sub.trim();
        if (trimmed.length === 22) {
            var buf = base64UrlToUint8Array(trimmed);
            if (buf.length !== 16) {
                return null;
            }
            return [
                bytesToHex(buf, [3, 2, 1, 0]),
                bytesToHex(buf, [5, 4]),
                bytesToHex(buf, [7, 6]),
                bytesToHex(buf, [8, 9]),
                bytesToHex(buf, [10, 11, 12, 13, 14, 15])
            ].join('-').toLowerCase();
        }
        if (/^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/.test(trimmed)) {
            return trimmed.toLowerCase();
        }
        return null;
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

    function buildDeniedResult(errorCode, errorMessage, opts) {
        var info = opts || {};
        var scope = typeof info.subjectScope === 'number' ? info.subjectScope : 1;
        return {
            isGranted: false,
            outcome: 'DENIED',
            subjectScope: info.subjectScope || null,
            subjectId: info.subjectId || '',
            subjectLabel: info.subjectLabel || 'Unknown',
            contractorOrgId: info.contractorOrgId || '',
            badgeVersion: typeof info.badgeVersion === 'number' ? info.badgeVersion : 0,
            validUntilUnix: typeof info.validUntilUnix === 'number' ? info.validUntilUnix : null,
            deficiencies: [
                {
                    ruleCode: errorCode,
                    ruleName: info.ruleName || 'Offline Verification',
                    scope: scope,
                    reason: errorMessage
                }
            ],
            errorCode: errorCode,
            errorMessage: errorMessage
        };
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

    async function verifyTokenOffline(tenantId, token) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            return buildDeniedResult('INVALID-TOKEN', 'Tenant ID is required for verification.');
        }

        var raw = String(token || '').trim();
        if (!raw) {
            return buildDeniedResult('INVALID-TOKEN', 'QR token is empty.');
        }

        var parts = raw.split('.');
        if (parts.length !== 3 || !parts[0] || !parts[1] || !parts[2]) {
            return buildDeniedResult('INVALID-TOKEN', 'QR token must be a compact 3-part JWS.');
        }

        var header;
        try {
            header = decodeBase64UrlJson(parts[0]);
        } catch {
            return buildDeniedResult('INVALID-TOKEN', 'QR token header is malformed.');
        }

        if (!header || header.alg !== 'ES256') {
            return buildDeniedResult('INVALID-TOKEN', 'QR token algorithm must be ES256.');
        }

        if (!header.kid || typeof header.kid !== 'string') {
            return buildDeniedResult('UNKNOWN-KEY', 'QR token header is missing key ID (kid).');
        }

        var jwks = await getJwksForTenant(tid);
        if (!jwks || !Array.isArray(jwks.keys)) {
            return buildDeniedResult(
                'UNKNOWN-KEY',
                'Signing keys (JWKS) are not cached for tenant "' + tid + '". Refresh offline keys while online.'
            );
        }

        var jwk = null;
        for (var i = 0; i < jwks.keys.length; i++) {
            if (jwks.keys[i] && jwks.keys[i].kid === header.kid) {
                jwk = jwks.keys[i];
                break;
            }
        }

        if (!jwk || !jwk.x || !jwk.y) {
            return buildDeniedResult(
                'UNKNOWN-KEY',
                'Signing key "' + header.kid + '" was not found in cached JWKS for tenant "' + tid + '".'
            );
        }

        var sigBytes;
        try {
            sigBytes = base64UrlToUint8Array(parts[2]);
        } catch {
            return buildDeniedResult('INVALID-SIGNATURE', 'QR token signature is not valid Base64Url.');
        }

        if (sigBytes.length !== 64) {
            return buildDeniedResult('INVALID-SIGNATURE', 'QR token ES256 signature must be 64 bytes (IEEE P1363).');
        }

        if (!window.crypto || !window.crypto.subtle) {
            return buildDeniedResult('INVALID-SIGNATURE', 'Web Crypto API is unavailable in this browser context.');
        }

        var signatureValid = false;
        try {
            var cryptoKey = await window.crypto.subtle.importKey(
                'jwk',
                {
                    kty: 'EC',
                    crv: 'P-256',
                    x: jwk.x,
                    y: jwk.y
                },
                {
                    name: 'ECDSA',
                    namedCurve: 'P-256'
                },
                false,
                ['verify']
            );

            var signingInputBytes = asciiToUint8Array(parts[0] + '.' + parts[1]);
            signatureValid = await window.crypto.subtle.verify(
                {
                    name: 'ECDSA',
                    hash: { name: 'SHA-256' }
                },
                cryptoKey,
                sigBytes,
                signingInputBytes
            );
        } catch (err) {
            return buildDeniedResult(
                'INVALID-SIGNATURE',
                'ES256 verification error: ' + (err && err.message ? err.message : 'invalid key or signature.')
            );
        }

        if (!signatureValid) {
            return buildDeniedResult('INVALID-SIGNATURE', 'QR token ES256 signature verification failed.');
        }

        var claims;
        try {
            claims = decodeBase64UrlJson(parts[1]);
        } catch {
            return buildDeniedResult('INVALID-TOKEN', 'QR token payload is malformed.');
        }

        if (!claims || typeof claims !== 'object') {
            return buildDeniedResult('INVALID-TOKEN', 'QR token payload is empty.');
        }

        var claimTenant = normalizeTenantId(claims.tid);
        if (claimTenant !== tid) {
            return buildDeniedResult(
                'TENANT-MISMATCH',
                'QR token tenant "' + (claims.tid || '') + '" does not match expected tenant "' + tid + '".'
            );
        }

        var subjectScope = null;
        if (claims.typ === 'worker') {
            subjectScope = 1;
        } else if (claims.typ === 'equipment') {
            subjectScope = 2;
        } else {
            return buildDeniedResult('INVALID-TOKEN', 'Unsupported QR subject type "' + (claims.typ || '') + '".');
        }

        var subjectId = null;
        try {
            subjectId = decodeDotNetGuidSub(claims.sub);
        } catch {
            subjectId = null;
        }
        if (!subjectId) {
            return buildDeniedResult('INVALID-TOKEN', 'QR token subject identifier is invalid.', {
                subjectScope: subjectScope
            });
        }

        var claimMeta = {
            subjectScope: subjectScope,
            subjectId: subjectId,
            subjectLabel: claims.lbl || 'Unknown',
            contractorOrgId: claims.org || '',
            badgeVersion: typeof claims.ver === 'number' ? claims.ver : 0,
            validUntilUnix: typeof claims.exp === 'number' ? claims.exp : null
        };

        var nowSec = Math.floor(Date.now() / 1000);
        if (typeof claims.exp !== 'number' || !(claims.exp > nowSec)) {
            return buildDeniedResult(
                'TOKEN-EXPIRED',
                'QR badge token has expired (exp=' + String(claims.exp || 0) + ').',
                claimMeta
            );
        }

        var revocations = await getRevocationsForTenant(tid);
        if (!revocations) {
            return buildDeniedResult(
                'REVOCATIONS-NOT-CACHED',
                'Offline revocations snapshot is not cached; refresh offline keys while online.',
                claimMeta
            );
        }

        var entry = null;
        var allSubjects = Array.isArray(revocations.allSubjects) ? revocations.allSubjects : [];
        for (var j = 0; j < allSubjects.length; j++) {
            var candidate = allSubjects[j];
            if (candidate && String(candidate.subjectId || '').toLowerCase() === subjectId) {
                entry = candidate;
                break;
            }
        }

        if (!entry && Array.isArray(revocations.revokedOrInactive)) {
            for (var k = 0; k < revocations.revokedOrInactive.length; k++) {
                var rev = revocations.revokedOrInactive[k];
                if (rev && String(rev.subjectId || '').toLowerCase() === subjectId) {
                    entry = rev;
                    break;
                }
            }
        }

        if (entry) {
            if (entry.isRevokedOrInactive === true) {
                return buildDeniedResult(
                    'SUBJECT-REVOKED',
                    'Subject status is inactive or revoked (' +
                        (entry.subjectStatus || 'Inactive') + ' / org ' + (entry.orgStatus || 'Unknown') + ').',
                    claimMeta
                );
            }

            if (typeof entry.badgeVersion === 'number' && Number(claims.ver) < entry.badgeVersion) {
                return buildDeniedResult(
                    'BADGE-REVOKED',
                    'QR badge version v' + claims.ver + ' has been superseded by v' + entry.badgeVersion + '.',
                    claimMeta
                );
            }
        }

        return {
            isGranted: true,
            outcome: 'GRANTED',
            subjectScope: subjectScope,
            subjectId: subjectId,
            subjectLabel: claimMeta.subjectLabel,
            contractorOrgId: claimMeta.contractorOrgId,
            badgeVersion: claimMeta.badgeVersion,
            validUntilUnix: claimMeta.validUntilUnix,
            deficiencies: [],
            errorCode: null,
            errorMessage: null
        };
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

    async function uploadEvidence(tenantId, fileInputId) {
        var tid = normalizeTenantId(tenantId);
        if (!tid) {
            throw new Error('Tenant ID is required to upload evidence.');
        }

        var input = document.getElementById(fileInputId);
        if (!input || !input.files || input.files.length === 0) {
            throw new Error('Please choose a PDF or image file to upload.');
        }

        var formData = new FormData();
        formData.append('file', input.files[0]);

        var response = await fetch('/api/v1/tenants/' + encodeURIComponent(tid) + '/evidence', {
            method: 'POST',
            credentials: 'same-origin',
            body: formData
        });

        if (!response.ok) {
            var message = 'Evidence upload failed (HTTP ' + response.status + ').';
            try {
                var errJson = await response.json();
                if (errJson && (errJson.error || errJson.Error)) {
                    message = errJson.error || errJson.Error;
                }
            } catch {
                // Keep default HTTP message
            }
            throw new Error(message);
        }

        return await response.json();
    }

    async function startCamera(videoId, dotNetRef) {
        stopCamera(videoId);

        var video = document.getElementById(videoId);
        if (!video) {
            return {
                cameraActive: false,
                barcodeDetectorSupported: 'BarcodeDetector' in window,
                message: 'Video element "' + videoId + '" was not found.'
            };
        }

        if (!navigator.mediaDevices || typeof navigator.mediaDevices.getUserMedia !== 'function') {
            return {
                cameraActive: false,
                barcodeDetectorSupported: 'BarcodeDetector' in window,
                message: 'Camera API (getUserMedia) is unavailable; use manual QR token paste.'
            };
        }

        var stream;
        try {
            stream = await navigator.mediaDevices.getUserMedia({
                video: { facingMode: { ideal: 'environment' } },
                audio: false
            });
        } catch (err) {
            return {
                cameraActive: false,
                barcodeDetectorSupported: 'BarcodeDetector' in window,
                message: (err && err.message ? err.message : 'Camera permission denied.') + ' Use manual QR token paste.'
            };
        }

        video.srcObject = stream;
        video.setAttribute('playsinline', 'true');
        video.muted = true;
        try {
            await video.play();
        } catch {
            // Autoplay might settle on metadata load
        }

        var hasBarcodeDetector = typeof window.BarcodeDetector === 'function';
        var detector = null;
        if (hasBarcodeDetector) {
            try {
                detector = new window.BarcodeDetector({ formats: ['qr_code'] });
            } catch {
                hasBarcodeDetector = false;
                detector = null;
            }
        }

        var fallbackCanvas = document.createElement('canvas');
        fallbackCanvas.width = 320;
        fallbackCanvas.height = 240;
        var fallbackCtx = fallbackCanvas.getContext('2d');

        var state = {
            stream: stream,
            rafId: 0,
            stopped: false,
            lastScanAt: 0,
            lastToken: '',
            lastTokenAt: 0
        };
        activeCameras[videoId] = state;

        async function pollFrame(ts) {
            if (state.stopped) {
                return;
            }

            if (ts - state.lastScanAt >= 200 && video.readyState >= 2) {
                state.lastScanAt = ts;
                if (detector) {
                    try {
                        var barcodes = await detector.detect(video);
                        if (barcodes && barcodes.length > 0) {
                            var rawValue = String(barcodes[0].rawValue || '').trim();
                            var now = Date.now();
                            if (rawValue && (rawValue !== state.lastToken || (now - state.lastTokenAt) >= 1500)) {
                                state.lastToken = rawValue;
                                state.lastTokenAt = now;
                                if (dotNetRef && typeof dotNetRef.invokeMethodAsync === 'function') {
                                    dotNetRef.invokeMethodAsync('OnQrDetectedAsync', rawValue).catch(function () { });
                                }
                            }
                        }
                    } catch {
                        // Ignore transient decode frame errors
                    }
                } else if (fallbackCtx && video.videoWidth > 0 && video.videoHeight > 0) {
                    try {
                        fallbackCtx.drawImage(video, 0, 0, fallbackCanvas.width, fallbackCanvas.height);
                    } catch {
                        // Ignore snapshot draw errors
                    }
                }
            }

            if (!state.stopped) {
                state.rafId = window.requestAnimationFrame(pollFrame);
            }
        }

        state.rafId = window.requestAnimationFrame(pollFrame);

        return {
            cameraActive: true,
            barcodeDetectorSupported: hasBarcodeDetector,
            message: hasBarcodeDetector
                ? 'Camera active with native BarcodeDetector QR scanning.'
                : 'Camera preview active. Native BarcodeDetector is unsupported in this browser; use manual QR paste or test badge picker.'
        };
    }

    function stopCamera(videoId) {
        var state = activeCameras[videoId];
        if (state) {
            state.stopped = true;
            if (state.rafId) {
                window.cancelAnimationFrame(state.rafId);
            }
            if (state.stream && typeof state.stream.getTracks === 'function') {
                var tracks = state.stream.getTracks();
                for (var i = 0; i < tracks.length; i++) {
                    tracks[i].stop();
                }
            }
            delete activeCameras[videoId];
        }

        var video = document.getElementById(videoId);
        if (video && video.srcObject) {
            try {
                var vTracks = video.srcObject.getTracks();
                for (var j = 0; j < vTracks.length; j++) {
                    vTracks[j].stop();
                }
            } catch {
                // Ignore cleanup error
            }
            video.srcObject = null;
        }
    }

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

    function registerConnectivity(dotNetRef) {
        if (dotNetRef && connectivityDotNetRefs.indexOf(dotNetRef) === -1) {
            connectivityDotNetRefs.push(dotNetRef);
        }
        updateOfflineClass();
        ensureReconnectModalObserver();
        return Boolean(navigator.onLine);
    }

    function unregisterConnectivity(dotNetRef) {
        if (!dotNetRef) {
            return;
        }
        connectivityDotNetRefs = connectivityDotNetRefs.filter(function (ref) {
            if (!ref || ref === dotNetRef) {
                return false;
            }
            if (typeof dotNetRef._id !== 'undefined' && ref._id === dotNetRef._id) {
                return false;
            }
            return true;
        });
    }

    function isOnline() {
        return Boolean(navigator.onLine);
    }

    function printPage() {
        window.print();
    }

    updateOfflineClass();
    window.addEventListener('online', function () {
        handleConnectivityChange().catch(function () { });
    });
    window.addEventListener('offline', function () {
        handleConnectivityChange().catch(function () { });
    });
    document.addEventListener('DOMContentLoaded', function () {
        initOfflineController();
    });

    window.documentaGatePass = {
        startCamera: startCamera,
        stopCamera: stopCamera,
        refreshOfflineCache: refreshOfflineCache,
        cacheContractorBadge: cacheContractorBadge,
        getCachedBadge: getCachedBadge,
        verifyTokenOffline: verifyTokenOffline,
        queueOfflineScan: queueOfflineScan,
        getPendingScans: getPendingScans,
        getPendingScanCount: getPendingScanCount,
        syncOfflineScans: syncOfflineScans,
        uploadEvidence: uploadEvidence,
        registerConnectivity: registerConnectivity,
        unregisterConnectivity: unregisterConnectivity,
        initOfflineController: initOfflineController,
        isOnline: isOnline,
        printPage: printPage
    };
})();
