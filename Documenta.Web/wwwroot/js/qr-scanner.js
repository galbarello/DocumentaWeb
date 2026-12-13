(function () {
    'use strict';

    var gp = window.__documentaGpInternal = window.__documentaGpInternal || {};
    var activeCameras = Object.create(null);
    gp.connectivityDotNetRefs = gp.connectivityDotNetRefs || [];
    function normalizeTenantId(tid) { return gp.normalizeTenantId(tid); }
    function updateOfflineClass() { return gp.updateOfflineClass(); }
    function ensureReconnectModalObserver() { return gp.ensureReconnectModalObserver(); }
    function handleConnectivityChange() { return gp.handleConnectivityChange(); }
    function initOfflineController(tid) { return gp.initOfflineController(tid); }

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

    function registerConnectivity(dotNetRef) {
        if (dotNetRef && gp.connectivityDotNetRefs.indexOf(dotNetRef) === -1) {
            gp.connectivityDotNetRefs.push(dotNetRef);
        }
        updateOfflineClass();
        ensureReconnectModalObserver();
        return Boolean(navigator.onLine);
    }

    function unregisterConnectivity(dotNetRef) {
        if (!dotNetRef) {
            return;
        }
        for (var i = gp.connectivityDotNetRefs.length - 1; i >= 0; i--) {
            var ref = gp.connectivityDotNetRefs[i];
            if (!ref || ref === dotNetRef || (typeof dotNetRef._id !== 'undefined' && ref._id === dotNetRef._id)) {
                gp.connectivityDotNetRefs.splice(i, 1);
            }
        }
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
        refreshOfflineCache: function (tid) { return gp.refreshOfflineCache(tid); },
        cacheContractorBadge: function (tid, sub, payload) { return gp.cacheContractorBadge(tid, sub, payload); },
        getCachedBadge: function (tid, sub) { return gp.getCachedBadge(tid, sub); },
        verifyTokenOffline: function (tid, tok) { return gp.verifyTokenOffline(tid, tok); },
        queueOfflineScan: function (tid, item) { return gp.queueOfflineScan(tid, item); },
        getPendingScans: function (tid) { return gp.getPendingScans(tid); },
        getPendingScanCount: function (tid) { return gp.getPendingScanCount(tid); },
        syncOfflineScans: function (tid) { return gp.syncOfflineScans(tid); },
        uploadEvidence: uploadEvidence,
        registerConnectivity: registerConnectivity,
        unregisterConnectivity: unregisterConnectivity,
        initOfflineController: initOfflineController,
        isOnline: isOnline,
        printPage: printPage
    };
})();
