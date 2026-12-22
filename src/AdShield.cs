namespace OakBB;

/// <summary>Hides recognized ad placements in the page, including ads added after navigation.</summary>
public static class AdShield
{
    public const string Script = """
        (() => {
          if (!/^https?:$/.test(location.protocol) || /^(oakbb\.home|oakbb\.user)$/.test(location.hostname)) return;
          try {
            const bridge = window.chrome?.webview?.hostObjects?.sync?.OakBridge;
            if (!bridge || JSON.parse(bridge.GetProtection()).ads !== true) return;
          } catch { return; }

          const isSite = domain => location.hostname === domain || location.hostname.endsWith('.' + domain);
          const youtube = isSite('youtube.com') || isSite('youtube-nocookie.com');
          const social = isSite('facebook.com') || isSite('instagram.com') || isSite('tiktok.com');
          const rules = [
            'ins.adsbygoogle', '[data-ad-client][data-ad-slot]', '[data-google-query-id]',
            '[id^="div-gpt-ad"]', '[id^="google_ads_"]', 'iframe[id^="aswift_"]',
            '.ad-slot', '.ad-unit', '.ad-banner', '.ad-frame', '.sidebar-ad', '.footer-ad',
            '.top-ad', '.inline-ad', '.ad-placeholder', '.wikia-ad',
            '.OUTBRAIN', '.outbrain-widget', '.taboola',
            '[aria-label="Advertisement" i]', '[aria-label="Advertisements" i]',
            '[data-oakbb-ad-frame]'
          ];
          if (location.hostname === 'minecraftskins.com' || location.hostname === 'www.minecraftskins.com') {
            const placement = '#venatus-video-container';
            rules.push('[data-gamera-placement-container]', '#vm-takeover',
              'body > span:has(> [data-gamera-placement-container])',
              '.main > .top-ads', '.content-ads', '.antiblock-wrapper:has(> .content-ads)',
              placement, 'iframe[src^="https://imasdk.googleapis.com/"]');
            // The floating player replaces videos between ads. Hidden media can still play audio.
            const stopAd = video => {
              if (!video.closest(placement)) return;
              video.muted = true;
              video.pause();
            };
            document.addEventListener('play', event => {
              if (event.target instanceof HTMLVideoElement) stopAd(event.target);
            }, true);
            for (const video of document.querySelectorAll(placement + ' video')) stopAd(video);
          }
          if (youtube) rules.push(
            'ytd-ad-slot-renderer', 'ytd-in-feed-ad-layout-renderer', 'ytd-promoted-sparkles-web-renderer',
            'ytd-promoted-video-renderer', 'ytd-display-ad-renderer', 'ytd-ad-placement-renderer',
            'ytd-companion-slot-renderer', 'ytd-promoted-sparkles-text-search-renderer',
            'ytd-banner-promo-renderer', 'ytm-promoted-video-renderer',
            'ytd-reel-video-renderer:has(ytd-ad-slot-renderer,ytm-promoted-video-renderer)',
            'ytd-rich-item-renderer:has(yt-promoted-card,ytd-in-feed-ad-layout-renderer)',
            'yt-promoted-card', 'feed-ad-metadata-view-model', '#masthead-ad', '#player-ads',
            'ytd-rich-item-renderer:has(ytd-ad-slot-renderer, ytd-display-ad-renderer)',
            'ytd-rich-section-renderer:has(yt-promoted-card)',
            '.ytp-ad-overlay-container'
          );
          if (isSite('reddit.com')) rules.push('shreddit-ad-post');
          if (isSite('x.com') || isSite('twitter.com')) rules.push('[data-testid="placementTracking"]');
          const tiktok = isSite('tiktok.com');
          if (tiktok) rules.push('[data-e2e="sponsored-item"]', '[data-e2e="ad-container"]',
            '[data-e2e="recommend-list-item-container"]:has([data-e2e="ad-label"],[data-e2e="sponsored-item"])',
            'article:has([data-e2e="ad-label"],[data-e2e="sponsored-item"])');
          const adLabel = '[aria-label="Sponsored" i], [aria-label="Promoted" i]';
          if (social) rules.push(
            'article:has(' + adLabel + ')', '[role="article"]:has(' + adLabel + ')'
          );

          const adHosts = [
            'doubleclick.net', 'googlesyndication.com', 'googleadservices.com', 'amazon-adsystem.com',
            'adnxs.com', 'rubiconproject.com', 'pubmatic.com', 'openx.net', 'smartadserver.com',
            'adform.net', 'teads.tv', 'exoclick.com', 'ads.tiktok.com', 'an.facebook.com',
            'vntsm.com', 'hb.vntsm.io', 'edge.venatusmedia.com'
          ];
          const adFramePaths = new Set(['adframe', 'adframe.html', 'popunder', 'silver-surfer', 'silver-surfer.html']);

          function updateFrame(frame) {
            let blocked = false;
            try {
              const src = new URL(frame.getAttribute('src') || 'about:blank', document.baseURI);
              if (/^https?:$/.test(src.protocol)) {
                blocked = adHosts.some(host => src.hostname === host || src.hostname.endsWith('.' + host)) ||
                  src.pathname.toLowerCase().split('/').some(part => adFramePaths.has(part));
              }
            } catch {}
            frame.toggleAttribute('data-oakbb-ad-frame', blocked);
          }

          function installCosmeticRules() {
            const style = document.createElement('style');
            style.textContent = rules.join(',') + '{display:none!important}';
            (document.head || document.documentElement).appendChild(style);
            for (const frame of document.querySelectorAll('iframe')) updateFrame(frame);

            const frames = new Set();
            let scheduled = false;
            const observer = new MutationObserver(records => {
              for (const record of records) {
                if (record.type === 'attributes') frames.add(record.target);
                for (const node of record.addedNodes) {
                  if (node.nodeType !== 1) continue;
                  if (node.matches('iframe')) frames.add(node);
                  for (const frame of node.querySelectorAll('iframe')) frames.add(frame);
                }
              }
              if (scheduled || frames.size === 0) return;
              scheduled = true;
              queueMicrotask(() => {
                for (const frame of frames) {
                  if (frame.isConnected && frame.matches('iframe')) updateFrame(frame);
                }
                frames.clear();
                scheduled = false;
              });
            });
            observer.observe(document.documentElement, {
              childList: true, subtree: true, attributes: true, attributeFilter: ['src']
            });
          }

          if (youtube || tiktok) {
            function removeAdFields(root) {
              if (tiktok) {
                // Only remove explicitly marked entries in feed responses.
                let changed = false;
                for (const key of ['itemList', 'item_list', 'aweme_list']) {
                  if (!Array.isArray(root?.[key])) continue;
                  const items = root[key].filter(item => !(item?.isAd === true ||
                    item?.isAd === 1 || item?.is_ads === true || item?.is_ads === 1));
                  if (items.length === root[key].length) continue;
                  root[key] = items;
                  changed = true;
                }
                return changed;
              }
              const fields = new Set(['adPlacements', 'adSlots', 'playerAds', 'adBreakHeartbeatParams']);
              const pending = [root];
              const visited = new WeakSet();
              let changed = false;
              while (pending.length) {
                const node = pending.pop();
                if (!node || typeof node !== 'object' || visited.has(node)) continue;
                visited.add(node);
                for (const key of Object.keys(node)) {
                  if (fields.has(key)) {
                    if (Reflect.deleteProperty(node, key)) changed = true;
                  } else if (node[key] && typeof node[key] === 'object') {
                    pending.push(node[key]);
                  }
                }
              }
              return changed;
            }

            if (youtube) try {
              let initialResponse = window.ytInitialPlayerResponse;
              if (initialResponse) removeAdFields(initialResponse);
              Object.defineProperty(window, 'ytInitialPlayerResponse', {
                configurable: true,
                get() { return initialResponse; },
                set(value) {
                  try { removeAdFields(value); } catch {}
                  initialResponse = value;
                }
              });
            } catch {}

            function isPlayerRequest(value) {
              try {
                const uri = new URL(typeof value === 'string' || value instanceof URL ? value : value.url, location.href);
                if (tiktok) return (uri.hostname === 'tiktok.com' || uri.hostname.endsWith('.tiktok.com')) &&
                  /^\/api\/(recommend|following|foryou)\/item_list\/?$/.test(uri.pathname);
                return /^\/youtubei\/v1\/(player|reel\/reel_item_watch)\/?$/.test(uri.pathname) &&
                  (uri.origin === location.origin || uri.origin === 'https://youtubei.googleapis.com');
              } catch { return false; }
            }

            if (window.fetch) {
              const fetchOriginal = window.fetch;
              window.fetch = function(...args) {
                const response = fetchOriginal.apply(this, args);
                if (!isPlayerRequest(args[0])) return response;
                return response.then(async original => {
                  if (!original.ok) return original;
                  try {
                    const data = await original.clone().json();
                    if (!removeAdFields(data)) return original;
                    const headers = new Headers(original.headers);
                    headers.delete('content-length');
                    headers.delete('content-encoding');
                    return new Response(JSON.stringify(data), {
                      status: original.status, statusText: original.statusText, headers
                    });
                  } catch { return original; }
                });
              };
            }

            const patched = new WeakSet();
            const xhrOpen = XMLHttpRequest.prototype.open;
            XMLHttpRequest.prototype.open = function(method, url, ...args) {
              if (patched.delete(this)) {
                delete this.responseText;
                delete this.response;
              }
              const opened = xhrOpen.call(this, method, url, ...args);
              if (!isPlayerRequest(url)) return opened;
              this.addEventListener('load', () => {
                try {
                  if (this.responseType === 'json') {
                    removeAdFields(this.response);
                  } else if (this.responseType === '' || this.responseType === 'text') {
                    const data = JSON.parse(this.responseText);
                    if (!removeAdFields(data)) return;
                    const text = JSON.stringify(data);
                    patched.add(this);
                    Object.defineProperty(this, 'responseText', { configurable: true, get: () => text });
                    Object.defineProperty(this, 'response', { configurable: true, get: () => text });
                  }
                } catch {}
              }, { once: true });
              return opened;
            };

          }
          if (youtube) {
            const skipSelector = [
              '.ytp-skip-ad-button-modern', 'button.ytp-ad-skip-button-slot',
              '.ytp-ad-skip-button', '.ytp-ad-skip-button-modern',
              '.ytp-skip-ad-button', '.ytp-skip-ad-button-slot button', '.ytp-ad-overlay-close-button'
            ].join(',');
            setInterval(() => {
              if (document.hidden) return;
              const player = document.querySelector('.html5-video-player.ad-interrupting, #movie_player.ad-showing, .html5-video-player.ad-showing');
              for (const button of player?.querySelectorAll(skipSelector) || []) { if (!button.disabled && button.getClientRects().length) { button.click(); break; } }
            }, 700);
          }

          if (document.documentElement) installCosmeticRules();
          else document.addEventListener('DOMContentLoaded', installCosmeticRules, { once: true });
        })();
        """;
}
