import { mountDensityMap } from "./incident-density-map.js";

const form = document.getElementById('filters');
const statusMessage = document.getElementById('status');
const results = document.getElementById('results');
const token = localStorage.getItem('jwtToken');
const hourLabel = hour => String(hour).padStart(2, '0') + ':00';
const number = new Intl.NumberFormat('en-PH');
const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Manila', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
form.elements.through.value = today;
form.elements.from.value = today.slice(0, 7) + '-01';
let unmountMap;
let chart;
let profile;

async function readAnalytics(url) {
    const response = await fetch(url, { headers: { Authorization: 'Bearer ' + token } });
    if (response.status === 401 || response.status === 403) throw new Error('Your account cannot view staff incident analytics.');
    if (response.status === 400) throw new Error('Choose a date range of 1 to 93 days.');
    if (!response.ok) throw new Error('Incident analytics are temporarily unavailable.');
    return response.json();
}

async function loadAnalytics(event) {
    event?.preventDefault();
    if (!token) {
        statusMessage.textContent = 'Sign in through the staff dashboard to view analytics.';
        return;
    }
    const button = form.querySelector('button');
    if (button.disabled) return;
    button.disabled = true;
    results.hidden = true;
    statusMessage.textContent = 'Loading incident analytics…';
    try {
        const query = new URLSearchParams(new FormData(form));
        profile ??= await readAnalytics('/api/Auth/Me');
        const admin = profile.role === 'Admin';
        document.getElementById('monthly-report').hidden = !admin;
        const staffDensity = '/api/staff/incident-density';
        const verified = readAnalytics(staffDensity + '?' + query);
        const density = admin ? readAnalytics(staffDensity + '/linked?' + query) : verified;
        const [data, hourly] = await Promise.all([density, verified.catch(() => null)]);
        results.hidden = false;
        statusMessage.textContent = '';
        const { coverage } = data;
        const mapSource = admin ? 'Supabase PostGIS linked locations' : 'Verified incidents assigned to you';
        document.getElementById('active-filters').textContent = query.get('from') + ' through ' + query.get('through') +
            ' · Asia/Manila (UTC+08:00) · ' + mapSource;
        document.getElementById('coverage').textContent = coverage.mappedIncidents === null
            ? 'PostGIS location data is unavailable.'
            : number.format(coverage.mappedIncidents) + ' mapped of ' + number.format(coverage.matchingIncidents) + ' incidents.';
        document.getElementById('map-status').textContent = data.cells.length ?
            'Each square groups incidents into a 0.005° grid cell.' :
            coverage.mappedIncidents === null ? '' : 'No linked locations in this date range.';
        const mapElement = document.getElementById('density-map');
        unmountMap?.();
        mapElement.hidden = !data.cells.length;
        unmountMap = data.cells.length ? await mountDensityMap(mapElement, data.cells) : undefined;
        renderHours(hourly);
    } catch (error) {
        results.hidden = true;
        statusMessage.textContent = error.message;
    } finally {
        button.disabled = false;
    }
}

function renderHours(data) {
    const canvas = document.getElementById('hours');
    const peaks = document.getElementById('peaks');
    chart?.destroy();
    chart = undefined;
    canvas.hidden = !data?.peakHours.length;
    if (canvas.hidden) {
        peaks.textContent = data ? 'No verified incidents in this date range.' : 'Verified incident hours are unavailable.';
        return;
    }
    peaks.textContent = 'Peak hours: ' + data.peakHours.map(hourLabel).join(', ');
    chart = new Chart(canvas, {
        type: 'bar',
        data: { labels: data.hours.map(bucket => hourLabel(bucket.hour)),
            datasets: [{ label: 'Verified incidents', data: data.hours.map(bucket => bucket.count), backgroundColor: '#175e64' }] },
        options: { animation: false, scales: { y: { beginAtZero: true, ticks: { precision: 0 } } } }
    });
}

const reportForm = document.getElementById('report-filters');
const reportStatus = document.getElementById('report-status');
reportForm.elements.month.value = today.slice(0, 7);
form.addEventListener('submit', loadAnalytics);
loadAnalytics();

reportForm.addEventListener('submit', async event => {
    event.preventDefault();
    const month = reportForm.elements.month.value;
    const button = reportForm.querySelector('button');
    button.disabled = true;
    reportStatus.textContent = 'Preparing report…';
    try {
        const response = await fetch('/api/staff/reports/monthly-incidents/linked/' + encodeURIComponent(month) + '.pdf', {
            headers: { Authorization: 'Bearer ' + token }
        });
        if (response.status === 401 || response.status === 403) throw new Error('An administrator account is required.');
        if (response.status === 400) throw new Error('Choose a valid reporting month.');
        if (response.status === 503) throw new Error('The Supabase incident report is unavailable. Check the connection and try again.');
        if (!response.ok) throw new Error('The monthly report is temporarily unavailable.');

        const url = URL.createObjectURL(await response.blob());
        const download = document.createElement('a');
        download.href = url;
        download.download = 'Malanday_IncidentStatistics_' + month + '_Supabase_Draft.pdf';
        download.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        reportStatus.textContent = 'Draft PDF ready.';
    } catch (error) {
        reportStatus.textContent = error.message;
    } finally {
        button.disabled = false;
    }
});
