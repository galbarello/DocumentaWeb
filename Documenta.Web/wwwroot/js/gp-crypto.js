(function () {
    'use strict';

    var gp = window.__documentaGpInternal = window.__documentaGpInternal || {};
    function normalizeTenantId(tid) { return gp.normalizeTenantId(tid); }
    function getJwksForTenant(tid) { return gp.getJwksForTenant(tid); }
    function getRevocationsForTenant(tid) { return gp.getRevocationsForTenant(tid); }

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


    gp.verifyTokenOffline = verifyTokenOffline;
})();
