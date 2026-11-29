import { createHash } from 'node:crypto';
import { readFile, writeFile } from 'node:fs/promises';

const sourcePath = process.argv[2];
if (!sourcePath) throw Error('Pass the path to ne_50m_admin_0_map_units.geojson from Natural Earth v5.1.2.');
const input = await readFile(sourcePath);
const digest = createHash('sha256').update(input).digest('hex');
if (digest !== 'b8d421aca6e9e08e8cdf09cc26af111cc3e0deba4fe915611d58ade71e8a4db0')
  throw Error('The Natural Earth file does not match the pinned dataset.');
const source = JSON.parse(input);

const round = value => Math.round(value * 10_000) / 10_000;
const roundCoordinates = value => Array.isArray(value) ? value.map(roundCoordinates) : round(value);
const features = source.features.map(({ geometry, properties }) => ({
  type: 'Feature',
  properties: {
    name: properties.NAME_EN || properties.GEOUNIT,
    label: [round(properties.LABEL_Y), round(properties.LABEL_X)],
    minZoom: properties.MIN_LABEL,
    color: properties.MAPCOLOR7,
  },
  geometry: { type: geometry.type, coordinates: roundCoordinates(geometry.coordinates) },
}));
const output = new URL('./assets/hflink-world-countries.json', import.meta.url);
await writeFile(output, '{"type":"FeatureCollection","features":[\n' + features.map(feature => JSON.stringify(feature)).join(',\n') + '\n]}\n');
console.log(`Prepared ${features.length} Natural Earth map units.`);
