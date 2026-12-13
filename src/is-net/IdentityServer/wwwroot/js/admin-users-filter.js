// Admin > Users: client-side letter / domain filter for the user list.
(function () {
    const list      = document.getElementById('user-list');
    const letterNav = document.getElementById('letter-nav');
    const domainNav = document.getElementById('domain-nav');
    const countEl   = document.getElementById('user-count');
    if (!list || !letterNav) return;

    const items = Array.from(list.querySelectorAll('li[data-letter]'));

    let activeLetter = '*';
    let activeDomain = '*';

    // --- helpers ---

    function updateLetterNav() {
        // Which letters have at least one visible-by-domain item?
        const available = new Set(
            items
                .filter(li => activeDomain === '*' || li.dataset.domain === activeDomain)
                .map(li => li.dataset.letter)
        );
        letterNav.querySelectorAll('.letter-btn[data-filter]').forEach(btn => {
            const f = btn.dataset.filter;
            if (f === '*') { btn.classList.remove('no-match'); return; }
            btn.classList.toggle('no-match', !available.has(f));
        });
        // If current letter became unavailable, reset to '*'
        if (activeLetter !== '*' && !available.has(activeLetter)) {
            activeLetter = '*';
            setActive(letterNav, '*', 'letter-btn', 'filter');
        }
    }

    function applyFilters() {
        let visible = 0;
        items.forEach(li => {
            const ok = (activeLetter === '*' || li.dataset.letter === activeLetter) &&
                       (activeDomain === '*' || li.dataset.domain === activeDomain);
            li.style.display = ok ? '' : 'none';
            if (ok) visible++;
        });
        if (countEl) countEl.textContent = visible;
    }

    // compare via dataset instead of building a CSS selector from the (user-controlled) value
    function setActive(nav, value, cls, key) {
        nav.querySelectorAll('.' + cls).forEach(b => b.classList.toggle('active', b.dataset[key] === value));
    }

    // --- initial state ---
    updateLetterNav();

    // --- letter clicks ---
    letterNav.addEventListener('click', e => {
        const btn = e.target.closest('.letter-btn');
        if (!btn || btn.classList.contains('no-match')) return;
        e.preventDefault();
        activeLetter = btn.dataset.filter;
        setActive(letterNav, activeLetter, 'letter-btn', 'filter');
        applyFilters();
    });

    // --- domain clicks ---
    if (domainNav) {
        domainNav.addEventListener('click', e => {
            const btn = e.target.closest('.domain-btn');
            if (!btn) return;
            e.preventDefault();
            activeDomain = btn.dataset.domain;
            setActive(domainNav, activeDomain, 'domain-btn', 'domain');
            updateLetterNav();
            applyFilters();
        });
    }
})();
