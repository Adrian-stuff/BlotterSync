export async function loadIncidentAnalytics(root, signal) {
    const status = root.querySelector('#analytics-status');
    const content = root.querySelector('#analytics-content');
    try {
        const response = await fetch('/api/public/incident-analytics', { signal });
        if (response.status === 404) {
            status.textContent = 'Public incident aggregates are not available yet.';
            return;
        }
        if (!response.ok) throw new Error('Analytics request failed.');
        const feed = await response.json();
        signal.throwIfAborted();
        const cleanup = renderIncidentAnalytics(feed, content);
        status.hidden = true;
        return cleanup;
    } catch (error) {
        if (error.name === 'AbortError') return;
        content.hidden = true;
        status.textContent = 'Public incident trends are temporarily unavailable.';
    }
}

function renderIncidentAnalytics(feed, content) {
    content.querySelector('#analytics-demo').hidden = !feed.demo;
    const periodSelect = content.querySelector('#analytics-period');
    const table = content.querySelector('#analytics-rows');
    const colors = ['#166d73', '#a24b22', '#405993', '#785494', '#527626', '#875b25'];
    const count = (period, id) => period.cells.find(cell => cell.areaId === id)?.count ?? null;
    const chartOptions = {
        responsive: true,
        animation: false,
        scales: { y: { beginAtZero: true, ticks: { precision: 0 } } }
    };

    feed.periods.forEach((period, index) => periodSelect.add(new Option(period.label, String(index))));
    periodSelect.selectedIndex = periodSelect.options.length - 1;
    content.hidden = false;

    const map = window.L.map(content.querySelector('#analytics-map'), { scrollWheelZoom: false });
    const L = window.L;
    const areas = L.featureGroup().addTo(map);
    const trend = new window.Chart(content.querySelector('#analytics-trend'), {
        type: 'line',
        data: {
            labels: feed.periods.map(period => period.label),
            datasets: feed.areas.map((area, index) => ({
                label: area.label,
                data: feed.periods.map(period => count(period, area.id)),
                borderColor: colors[index % colors.length],
                pointRadius: 4,
                spanGaps: false
            }))
        },
        options: chartOptions
    });
    const bars = new window.Chart(content.querySelector('#analytics-areas'), {
        type: 'bar',
        data: { labels: feed.areas.map(area => area.label), datasets: [{ label: 'Published count', data: [], backgroundColor: colors[0] }] },
        options: chartOptions
    });

    function updatePeriod() {
        const period = feed.periods[periodSelect.selectedIndex];
        const values = feed.areas.map(area => count(period, area.id));
        const largest = Math.max(1, ...values.map(value => value ?? 0));
        areas.clearLayers();
        table.replaceChildren();
        feed.areas.forEach((area, index) => {
            const value = values[index];
            const label = value === null ? 'Withheld' : String(value);
            const tip = document.createElement('span');
            tip.textContent = area.label + ' · ' + label;
            L.rectangle([[area.south, area.west], [area.north, area.east]], {
                color: value === null ? '#526275' : colors[0],
                fillOpacity: value === null ? .12 : .28 + .55 * value / largest,
                weight: 2
            }).bindTooltip(tip, { permanent: true, direction: 'center' }).addTo(areas);
            const row = table.insertRow();
            const areaCell = document.createElement('th');
            areaCell.scope = 'row';
            areaCell.textContent = area.label;
            row.append(areaCell);
            row.insertCell().textContent = label;
        });
        map.fitBounds(areas.getBounds(), { padding: [18, 18], animate: false });
        bars.data.datasets[0].data = values;
        bars.update();
    }

    periodSelect.addEventListener('change', updatePeriod);
    updatePeriod();
    return () => {
        periodSelect.removeEventListener('change', updatePeriod);
        bars.destroy();
        trend.destroy();
        map.remove();
    };
}
