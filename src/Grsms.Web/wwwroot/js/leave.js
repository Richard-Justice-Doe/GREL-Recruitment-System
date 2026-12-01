// Phase 30 (docs/45): the leave form shows how many working days the chosen dates take (Monday to Friday, public holidays not
// counted). The server counts again when the form is sent; this is only a guide.
(function () {
    const start = document.querySelector('[data-leave-start]');
    const end = document.querySelector('[data-leave-end]');
    const out = document.querySelector('[data-leave-days]');
    if (!start || !end || !out) return;

    async function update() {
        if (!start.value || !end.value) { out.textContent = ''; return; }
        if (end.value < start.value) { out.textContent = 'The last day is before the first day.'; return; }
        try {
            const url = out.dataset.url + '?start=' + encodeURIComponent(start.value) + '&end=' + encodeURIComponent(end.value);
            const res = await fetch(url, { headers: { 'Accept': 'application/json' } });
            if (!res.ok) return;
            const data = await res.json();
            out.textContent = data.days === 1 ? '1 working day' : data.days + ' working days';
        } catch { out.textContent = ''; }
    }

    start.addEventListener('change', () => { if (!end.value || end.value < start.value) end.value = start.value; update(); });
    end.addEventListener('change', update);
    update();
})();
