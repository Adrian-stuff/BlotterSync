const leafletModule = "/vendor/leaflet-1.9.4/leaflet.js";
const halfCell = 0.0025;

export async function mountDensityMap(element, cells, signal) {
    await import(/* @vite-ignore */ leafletModule);
    if (signal?.aborted) return;

    const { L } = globalThis;
    const map = L.map(element, { scrollWheelZoom: false });
    const layers = L.featureGroup().addTo(map);
    const largest = Math.max(...cells.map(cell => cell.count));
    for (const { latitude, longitude, count } of cells) {
        const bounds = [[latitude - halfCell, longitude - halfCell], [latitude + halfCell, longitude + halfCell]];
        L.rectangle(bounds, { color: "#175e64", fillOpacity: 0.22 + 0.58 * count / largest })
            .bindTooltip(count + (count === 1 ? " incident" : " incidents"))
            .addTo(layers);
    }
    L.control.scale({ imperial: false }).addTo(map);
    const fit = () => map.fitBounds(layers.getBounds(), { padding: [20, 20], maxZoom: 14 });
    fit();
    const resize = new ResizeObserver(() => map.invalidateSize({ pan: false }));
    resize.observe(element);
    return () => {
        resize.disconnect();
        map.remove();
    };
}
