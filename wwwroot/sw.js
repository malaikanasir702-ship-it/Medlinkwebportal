const CACHE_NAME = 'medlink-v2';
const OFFLINE_URL = '/offline.html';

// Files to pre-cache so the offline page works without any network
// NOTE: offline.html uses zero external CDN dependencies — all CSS is inline.
const STATIC_ASSETS = [
    OFFLINE_URL,
    '/images/medlink-logo.png',
    '/images/Worried%20Blue%20Monster%20Doctor.png',
];

// ── Install: pre-cache offline page assets ────────────────────────────────
self.addEventListener('install', (event) => {
    event.waitUntil(
        caches.open(CACHE_NAME).then((cache) => {
            return cache.addAll(STATIC_ASSETS);
        })
    );
    self.skipWaiting();
});

// ── Activate: clean up old caches ─────────────────────────────────────────
self.addEventListener('activate', (event) => {
    event.waitUntil(
        caches.keys().then((cacheNames) => {
            return Promise.all(
                cacheNames.map((cacheName) => {
                    if (cacheName !== CACHE_NAME) {
                        return caches.delete(cacheName);
                    }
                })
            );
        })
    );
    self.clients.claim();
});

// ── Fetch: serve offline page when navigation fails ───────────────────────
self.addEventListener('fetch', (event) => {

    // Only intercept same-origin navigation requests (page loads)
    if (event.request.mode === 'navigate') {
        event.respondWith(
            fetch(event.request).catch(() => {
                return caches.match(OFFLINE_URL);
            })
        );
        return;
    }

    // For static assets: cache-first, then network, then ignore
    event.respondWith(
        caches.match(event.request).then((cached) => {
            if (cached) return cached;

            return fetch(event.request).then((response) => {
                // Cache images, CSS, JS on first load
                const url = event.request.url;
                if (
                    response.ok &&
                    event.request.url.startsWith('http') &&
                    (url.includes('.css') || url.includes('.js') ||
                     url.includes('.png') || url.includes('.jpg') ||
                     url.includes('.webp') || url.includes('.svg') ||
                     url.includes('.woff'))
                ) {
                    const responseClone = response.clone();
                    caches.open(CACHE_NAME).then((cache) => {
                        cache.put(event.request, responseClone);
                    });
                }
                return response;
            }).catch(() => {
                // For images that fail offline, return nothing (graceful fail)
                return new Response('', { status: 408 });
            });
        })
    );
});

// ── Push Notifications ────────────────────────────────────────────────────
self.addEventListener('push', function (event) {
    if (event.data) {
        const payload = event.data.json();
        const options = {
            body: payload.body,
            icon: payload.icon || '/images/medlink-logo.png',
            badge: '/images/medlink-logo.png',
            data: payload.data
        };
        event.waitUntil(
            self.registration.showNotification(payload.title, options)
        );
    }
});

self.addEventListener('notificationclick', function (event) {
    event.notification.close();
    if (event.notification.data && event.notification.data.url) {
        event.waitUntil(
            clients.openWindow(event.notification.data.url)
        );
    }
});
