namespace OakBB;

internal static class WelcomeLeaves
{
    internal const string Script = """
        (() => {
          if (!document.body || matchMedia('(prefers-reduced-motion: reduce)').matches) return;
          const duration = 5000;
          const overlay = document.createElement('div');
          overlay.setAttribute('aria-hidden', 'true');
          Object.assign(overlay.style, {
            position: 'fixed', inset: '0', overflow: 'hidden', pointerEvents: 'none',
            zIndex: '2147483646'
          });
          document.body.append(overlay);
          const root = overlay.attachShadow({ mode: 'closed' });
          const ns = 'http://www.w3.org/2000/svg';
          const colors = ['#478b54', '#65a762', '#a38b4c', '#7aa662'];
          for (let i = 0; i < 24; i++) {
            const leaf = document.createElementNS(ns, 'svg');
            leaf.setAttribute('viewBox', '0 0 24 32');
            const size = 12 + Math.random() * 10;
            Object.assign(leaf.style, {
              position: 'absolute', left: (3 + Math.random() * 92) + '%', top: '-24px',
              width: size + 'px', height: size * 1.3 + 'px', opacity: '0'
            });
            const outline = document.createElementNS(ns, 'path');
            outline.setAttribute('d', 'M12 1c-2 3-6 3-6 6 0 2 3 2 2 4-1 1-7-1-7 3 0 3 5 3 5 5s-5 1-4 4c1 4 6 4 10 6 4-2 9-2 10-6 1-3-4-2-4-4s5-2 5-5c0-4-6-2-7-3-1-2 2-2 2-4 0-3-4-3-6-6z');
            outline.setAttribute('fill', colors[i % colors.length]);
            const stem = document.createElementNS(ns, 'path');
            stem.setAttribute('d', 'M12 8v23');
            stem.setAttribute('stroke', '#304c31');
            stem.setAttribute('stroke-width', '1');
            leaf.append(outline, stem);
            root.append(leaf);

            const delay = i < 6 ? 0 : 150 + Math.random() * 1700;
            const drift = -32 + Math.random() * 64;
            leaf.animate([
              { transform: 'translate(0, 0) rotate(-22deg)', opacity: 0 },
              { offset: .12, opacity: .85 },
              { offset: .56, transform: 'translate(' + drift + 'px, 59vh) rotate(35deg)', opacity: .8 },
              { transform: 'translate(' + drift / 2 + 'px, 108vh) rotate(95deg)', opacity: 0 }
            ], { duration: duration - delay, delay, easing: 'linear' });
          }
          setTimeout(() => overlay.remove(), duration);
        })();
        """;
}
