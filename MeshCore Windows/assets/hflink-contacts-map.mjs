import L from 'leaflet';
import { leafletLayer } from 'protomaps-leaflet';

const status = document.getElementById('status');
const position = document.getElementById('position');
const mapElement = document.getElementById('map');
const map = L.map(mapElement, { worldCopyJump: true }).setView([20, 0], 2);
const markers = L.featureGroup().addTo(map);
const stations = new Map();
let selected = null;
let total = 0;
let fitted = false;

const regularMarker = { radius: 7, color: '#083628', weight: 2, fillColor: '#38e18d', fillOpacity: 1 };
const selectedMarker = { radius: 10, color: '#181300', weight: 3, fillColor: '#ffd55d', fillOpacity: 1 };

function fitContacts() {
  map.invalidateSize({ pan: false });
  if (stations.size) {
    map.fitBounds(markers.getBounds(), { padding: [28, 28], maxZoom: 8, animate: false });
    fitted = true;
  }
}

function showSelection(center) {
  const entry = stations.get(selected);
  if (entry) {
    entry.marker.setStyle(selectedMarker).bringToFront();
    if (center) {
      map.invalidateSize({ pan: false });
      map.setView(entry.marker.getLatLng(), entry.grid.length >= 6 ? 10 : 8, { animate: false });
    }
    entry.marker.openTooltip();
    position.textContent = `${selected} · ${entry.grid} · approximate grid centre`;
  } else if (selected) {
    position.textContent = `${selected} · no Maidenhead locator reported`;
  } else {
    const missing = total - stations.size;
    position.textContent = missing ? `${stations.size} on map · ${missing} without a locator`
      : stations.size ? `${stations.size} on map · approximate grid centres` : 'No HF contacts heard yet';
  }
}

window.chrome.webview.addEventListener('message', ({ data }) => {
  if (data.type === 'focus') {
    const previous = stations.get(selected);
    if (previous) previous.marker.setStyle(regularMarker).closeTooltip();
    selected = data.callsign;
    if (!selected) fitContacts();
    showSelection(true);
    return;
  }
  if (data.type !== 'contacts') return;
  total = data.total;
  const previous = stations.get(selected);
  const callsigns = new Set(data.points.map(station => station.callsign));
  for (const [call, station] of stations) {
    if (callsigns.has(call)) continue;
    markers.removeLayer(station.marker);
    stations.delete(call);
  }
  for (const { callsign, grid, latitude, longitude } of data.points) {
    const current = stations.get(callsign);
    if (current?.grid === grid) continue;
    const name = document.createElement('span');
    name.textContent = `${callsign} · ${grid}`;
    if (current) markers.removeLayer(current.marker);
    const marker = L.circleMarker([latitude, longitude], { ...regularMarker, className: 'hf-contact-marker' })
      .bindTooltip(name).addTo(markers);
    stations.set(callsign, { grid, marker });
  }
  if (!fitted && !selected) fitContacts();
  showSelection(stations.get(selected) !== previous);
});
new ResizeObserver(() => map.invalidateSize({ pan: false })).observe(mapElement);
window.chrome.webview.postMessage('ready');

try {
  const response = await fetch('offline-map');
  if (!response.ok) throw new Error();
  const info = await response.json();
  if (!info.available) {
    status.textContent = 'Select an offline map in Command’s map settings to show a basemap.';
  } else {
    const maxZoom = info.maxZoom ?? 15;
    const tiles = info.format === 'pmtiles'
      ? leafletLayer({ url: new URL('offline-map.pmtiles', location.href).href, flavor: 'light',
          lang: 'en', maxZoom: 22, maxDataZoom: maxZoom, attribution: '© OpenStreetMap contributors · Protomaps' })
      : L.tileLayer(new URL('offline-tile/', location.href).href + '{z}/{x}/{y}',
          { maxZoom: 22, maxNativeZoom: maxZoom, attribution: 'Offline MBTiles · see map provider attribution' });
    tiles.addTo(map).bringToBack();
    status.textContent = info.name;
  }
} catch {
  status.textContent = 'The offline basemap could not be loaded.';
}
