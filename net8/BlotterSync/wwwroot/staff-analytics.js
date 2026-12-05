const form = document.getElementById('filters');
const statusMessage = document.getElementById('status');
const results = document.getElementById('results');
const token = localStorage.getItem('jwtToken');
const hourLabel = hour => String(hour).padStart(2, '0') + ':00';
const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Manila', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
form.elements.through.value = today;
form.elements.from.value = today.slice(0, 7) + '-01';
let map;
let layers;
let chart;

async function loadAnalytics(event) {
    event?.preventDefault();
    if (!token) {
        statusMessage.textContent = 'Sign in through the staff dashboard to view analytics.';
        return;
    }
    results.hidden = true;
    statusMessage.textContent = 'Loading incident analytics…';
    const button = form.querySelector('button');
    button.disabled = true;
    try {
        const response = await fetch('/api/staff/incident-density?' + new URLSearchParams(new FormData(form)), {
            headers: { Authorization: 'Bearer ' + token }
        });
        if (response.status === 401 || response.status === 403) throw new Error('Your account cannot view staff incident analytics.');
        if (response.status === 400) throw new Error('Choose a date range of 1 to 93 days.');
        if (!response.ok) throw new Error('Incident analytics are temporarily unavailable.');
        const data = await response.json();
        results.hidden = false;
        statusMessage.textContent = '';
        const { filters, coverage } = data;
        document.getElementById('active-filters').textContent = filters.from + ' through ' + filters.through +
            ' · ' + filters.timeZone + ' · ' + filters.scope + ' · ' + filters.incidents;
        document.getElementById('coverage').textContent = coverage.matchingIncidents + ' matching incidents · ' +
            (coverage.mappedIncidents === null ? 'PostGIS coverage unavailable' :
                coverage.mappedIncidents + ' mapped · ' + (coverage.matchingIncidents - coverage.mappedIncidents) + ' without a PostGIS point');
        document.getElementById('peaks').textContent = data.peakHours.length ?
            'Peak hours: ' + data.peakHours.map(hourLabel).join(', ') : 'No peak hours in this range.';
        document.getElementById('map-status').textContent = data.cells.length ?
            'Each square groups incidents into a 0.005° grid cell.' : 'No density cells to display.';
        const mapElement = document.getElementById('density-map');
        mapElement.hidden = !data.cells.length;
        if (data.cells.length) {
            map ??= L.map(mapElement, { scrollWheelZoom: false });
            layers ??= L.featureGroup().addTo(map);
            layers.clearLayers();
            const largest = Math.max(...data.cells.map(cell => cell.count));
            for (const cell of data.cells) {
                const half = .0025;
                L.rectangle([[cell.latitude - half, cell.longitude - half], [cell.latitude + half, cell.longitude + half]],
                    { color: '#175e64', fillOpacity: .22 + .58 * cell.count / largest })
                    .bindTooltip(String(cell.count) + ' incidents').addTo(layers);
            }
            map.invalidateSize();
            map.fitBounds(layers.getBounds(), { padding: [20, 20], maxZoom: 14 });
        }
        chart?.destroy();
        chart = new Chart(document.getElementById('hours'), {
            type: 'bar',
            data: { labels: data.hours.map(bucket => hourLabel(bucket.hour)),
                datasets: [{ label: 'Incidents', data: data.hours.map(bucket => bucket.count), backgroundColor: '#175e64' }] },
            options: { animation: false, scales: { y: { beginAtZero: true, ticks: { precision: 0 } } } }
        });
    } catch (error) {
        results.hidden = true;
        statusMessage.textContent = error.message;
    } finally {
        button.disabled = false;
    }
}

form.addEventListener('submit', loadAnalytics);
loadAnalytics();

const reportForm = document.getElementById('report-filters');
const reportStatus = document.getElementById('report-status');
if (token && localStorage.getItem('userRole') === 'Admin') {
    document.getElementById('monthly-report').hidden = false;
    reportForm.elements.month.value = today.slice(0, 7);
}

reportForm.addEventListener('submit', async event => {
    event.preventDefault();
    const month = reportForm.elements.month.value;
    const button = reportForm.querySelector('button');
    button.disabled = true;
    reportStatus.textContent = 'Preparing report…';
    try {
        const response = await fetch('/api/staff/reports/monthly-incidents/' + encodeURIComponent(month) + '.pdf', {
            headers: { Authorization: 'Bearer ' + token }
        });
        if (response.status === 401 || response.status === 403) throw new Error('An administrator account is required.');
        if (response.status === 400) throw new Error('Choose a valid reporting month.');
        if (!response.ok) throw new Error('The monthly report is temporarily unavailable.');

        const url = URL.createObjectURL(await response.blob());
        const download = document.createElement('a');
        download.href = url;
        download.download = 'Malanday_IncidentStatistics_' + month + '_Draft.pdf';
        download.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        reportStatus.textContent = 'Draft PDF ready.';
    } catch (error) {
        reportStatus.textContent = error.message;
    } finally {
        button.disabled = false;
    }
});
