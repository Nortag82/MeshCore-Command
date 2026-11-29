import L from 'leaflet';
import countries from './hflink-world-countries.json';

const fills = ['#354b57', '#46544c', '#455368', '#3a5856', '#50596b', '#53534c', '#465468'];

export function addWorldMap(map) {
  map.createPane('hfWorld').style.zIndex = '190';
  const labelPane = map.createPane('hfCountryLabels');
  labelPane.style.zIndex = '350';
  labelPane.style.pointerEvents = 'none';
  const renderer = L.canvas({ pane: 'hfWorld' });
  L.geoJSON(countries, {
    renderer, pane: 'hfWorld', interactive: false,
    style: ({ properties }) => ({
      weight: 1, color: '#8aa2ae', fillColor: fills[properties.color - 1] || fills[0], fillOpacity: 1,
    }),
  }).addTo(map);
  map.attributionControl.addAttribution('Natural Earth');

  const labels = L.layerGroup().addTo(map);
  const markers = countries.features
    .filter(({ properties }) => properties.label.every(Number.isFinite) && Number.isFinite(properties.minZoom))
    .map(({ properties }) => {
      const text = document.createElement('span');
      text.textContent = properties.name;
      const marker = L.marker(properties.label, {
        pane: 'hfCountryLabels', interactive: false, keyboard: false,
        icon: L.divIcon({ className: 'hf-country-label', html: text, iconSize: [0, 0] }),
      });
      return { marker, minZoom: Math.max(2, Math.ceil(properties.minZoom) + 1) };
    });

  function updateLabels() {
    const bounds = map.getBounds().pad(0.12);
    for (const { marker, minZoom } of markers) {
      if (map.getZoom() >= minZoom && bounds.contains(marker.getLatLng()))
        labels.addLayer(marker);
      else labels.removeLayer(marker);
    }
  }
  map.on('moveend', updateLabels);
  updateLabels();
  return labels;
}

function insideRing(ring, lat, lng) {
  let inside = false;
  for (let index = 0, previous = ring.length - 1; index < ring.length; previous = index++) {
    const [x, y] = ring[index];
    const [otherX, otherY] = ring[previous];
    if ((y > lat) !== (otherY > lat) && lng < x + (otherX - x) * (lat - y) / (otherY - y))
      inside = !inside;
  }
  return inside;
}

const areas = countries.features.flatMap(({ properties, geometry }) => {
  const polygons = geometry.type === 'Polygon' ? [geometry.coordinates] : geometry.coordinates;
  return polygons.map(([outer, ...holes]) => {
    let west = Infinity, east = -Infinity, south = Infinity, north = -Infinity;
    for (const [lng, lat] of outer) {
      west = Math.min(west, lng);
      east = Math.max(east, lng);
      south = Math.min(south, lat);
      north = Math.max(north, lat);
    }
    return { name: properties.name, outer, holes, west, east, south, north };
  });
});

export function countryAt({ lat, lng }) {
  const match = areas.find(area =>
    lng >= area.west && lng <= area.east && lat >= area.south && lat <= area.north &&
    insideRing(area.outer, lat, lng) && !area.holes.some(hole => insideRing(hole, lat, lng))
  );
  return match?.name ?? '';
}
