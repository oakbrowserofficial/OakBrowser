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
          const colors = ['#eafaff', '#9bd8ff', '#ffffff', '#82c5ef'];
          for (let i = 0; i < 36; i++) {
            const flake = document.createElementNS(ns, 'svg');
            flake.setAttribute('viewBox', '-12 -12 24 24');
            const size = 11 + Math.random() * 12;
            Object.assign(flake.style, {
              position:'absolute', left:((i + Math.random()) / 36 * 98) + '%', top:'-24px',
              width:size+'px', height:size+'px', opacity:'0', filter:'drop-shadow(0 1px 1px #287baa66)'
            });
            flake.setAttribute('stroke', colors[i % colors.length]);
            flake.setAttribute('stroke-width', '1.7');
            flake.setAttribute('stroke-linecap', 'round');
            flake.setAttribute('fill', 'none');
            for (let arm = 0; arm < 6; arm++) {
              const line = document.createElementNS(ns, 'path');
              line.setAttribute('d', 'M0 0V-10 M-3 -8L0 -5L3 -8');
              line.setAttribute('transform', 'rotate(' + arm * 60 + ')');
              flake.append(line);
            }
            root.append(flake);

            const delay = i % 6 === 0 ? 0 : 150 + Math.random() * 1700;
            const drift = -32 + Math.random() * 64;
            flake.animate([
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
