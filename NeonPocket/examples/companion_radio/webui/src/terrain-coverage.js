import L from 'leaflet';
import {distance,gridVisibility} from './terrain.js';

export const COVERAGE_GRID_SIZE = 241;
const colors = {clear:[47,212,119,92],fresnel:[255,174,45,115],blocked:[246,65,64,95],unknown:[160,172,182,100]};

export async function terrainCoverageRaster(source, {radius,receiverHeight,frequency,size = COVERAGE_GRID_SIZE,
  separateBlocked = false, possibleOnly = false, sample, isCurrent, onProgress = () => {}}) {
  const {position,height} = source;
  const scale = Math.cos(position[0] * Math.PI / 180);
  if (scale <= .08) throw Error('Terrain grid is unavailable at this latitude.');
  const half = (size - 1) / 2, step = radius / half / scale;
  const centre = L.CRS.EPSG3857.project(L.latLng(position));
  const project = (x,y) => L.CRS.EPSG3857.unproject(L.point(centre.x + x * step, centre.y + y * step));
  const points = [];
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    const point = project(x - half, half - y);
    points.push([point.lat, ((point.lng + 180) % 360 + 360) % 360 - 180]);
  }
  const heights = await sample(points);
  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = size;
  const context = canvas.getContext('2d'), image = context.createImageData(size,size);
  const open = separateBlocked ? new ImageData(size,size) : null;
  const blocked = separateBlocked ? new ImageData(size,size) : null;
  const totals = {clear:0,fresnel:0,blocked:0,unknown:0};
  for (let y = 0; y < size; y++) {
    if (!isCurrent()) throw Error('Inputs changed. Calculate again.');
    for (let x = 0; x < size; x++) {
      const i = y * size + x, dist = distance(position,points[i]);
      if (dist > radius) continue;
      const kind = gridVisibility(heights,size,x,y,dist,height,receiverHeight,frequency);
      const offset = i * 4;
      totals[kind]++;
      if ((!separateBlocked && !possibleOnly) || kind === 'clear' || kind === 'fresnel') image.data.set(colors[kind],offset);
      if (separateBlocked) (kind === 'blocked' ? blocked : open).data[offset + 3] = 255;
    }
    if (y % 8 === 0) {
      onProgress(y + 1, size);
      await new Promise(resolve => setTimeout(resolve,0));
    }
  }
  if (!isCurrent()) throw Error('Inputs changed. Calculate again.');
  context.putImageData(image,0,0);
  const bounds = [project(-half-.5,-half-.5),project(half+.5,half+.5)];
  function maskCanvas(data) {
    const layer = document.createElement('canvas');
    layer.width = layer.height = size;
    layer.getContext('2d').putImageData(data,0,0);
    return layer;
  }
  return {url:canvas.toDataURL('image/png'),bounds,totals,
    ...(separateBlocked ? {blocked:maskCanvas(blocked),other:maskCanvas(open)} : {})};
}
