import L from 'leaflet';
import {advertisedPosition, contactHopRoute, groupHopSources, heardChannelRoutes, hopIndex, locatedRouteSegments} from './contact-hop-model.js';
import {channelSender} from './channel-contact.js';
import {storedChannelPath} from './packet-path.js';
import {sampleTerrain} from './elevation.js';
import {terrainCoverageRaster} from './terrain-coverage.js';

const $ = id => document.getElementById(id);
const nameOf = node => node.advName || node.name || 'Unnamed node';
const colors = {repeater:'#256cb0',contact:'#11744c',local:'#0c6874',route:'#1f69ae'};

export function createContactHopMap({state, hex, terrain}) {
  let map, nodes, routeLayers, coverageLayers, selection = '', owner = '', frame = 0;
  let scan = null, result = null, view = null, fittedContacts = false;
  const active = () => state.view === 'contacthopmap';
  const ownerKey = () => hex(state.self?.publicKey);
  const search = $('hop-contact-search'), list = $('hop-contact-list'), calculate = $('hop-map-calculate');
  const status = $('hop-map-status');
  const cancel = $('hop-map-cancel');

  function sourcesInView() {
    if (!view || !map) return [];
    const bounds = map.getBounds(), centre = bounds.getCenter().lng;
    return view.groups.filter(({source}) => {
      const [lat,lon] = source.position;
      const lng = lon + 360 * Math.round((centre - lon) / 360);
      return bounds.intersects(L.latLng(lat,lng).toBounds(view.options.radius * 2));
    });
  }

  function updateCalculate() {
    const count = sourcesInView().length;
    calculate.disabled = count === 0 || !!scan;
    calculate.setAttribute('aria-busy', String(!!scan));
    calculate.textContent = scan ? 'Calculating coverage…' : 'Calculate coverage';
    calculate.title = count ? '' : 'No saved route has a mapped coverage source near this view.';
    cancel.hidden = !scan;
    if (scan) status.textContent = scan.progress;
    else if (result) status.textContent = result.summary;
    else status.textContent = count
      ? `Ready to calculate from ${count} ${count === 1 ? 'site' : 'sites'} near this view.`
      : calculate.title;
  }

  function init() {
    map = L.map('hop-map').setView([52,0],5);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom:18, attribution:'© <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
    }).addTo(map);
    map.createPane('hop-coverage').style.zIndex = '350';
    coverageLayers = L.layerGroup().addTo(map);
    routeLayers = L.layerGroup().addTo(map);
    nodes = L.layerGroup().addTo(map);
    map.on('moveend',updateCalculate);
  }

  function marker(position, label, color, radius, onClick) {
    const tip = document.createElement('span');
    tip.textContent = label;
    const dot = L.circleMarker(position, {radius, color:'#133043', fillColor:color, weight:2, fillOpacity:.95})
      .bindTooltip(tip).addTo(nodes);
    if (onClick) dot.on('click',onClick);
  }

  function select(key) {
    selection = key;
    const focused = list.contains(document.activeElement);
    render();
    if (focused) list.querySelector('[aria-pressed="true"]')?.focus({preventScroll:true});
  }

  function drawList(entries) {
    const query = search.value.trim().toLowerCase();
    const scroll = list.scrollTop, focused = list.contains(document.activeElement) ? document.activeElement.value : '';
    const items = document.createDocumentFragment();
    for (const entry of entries) {
      const name = nameOf(entry.contact);
      if (query && !name.toLowerCase().includes(query) && !entry.key.includes(query)) continue;
      const row = document.createElement('button'), title = document.createElement('strong'), detail = document.createElement('small');
      row.type = 'button';
      row.value = entry.key;
      row.setAttribute('aria-pressed',String(selection === entry.key));
      row.onclick = () => select(entry.key);
      title.textContent = name;
      detail.textContent = [entry.channel && `Heard on ${entry.channel} · unverified name`, entry.reported && 'Advertised position', entry.route && (entry.route.length
        ? `${entry.route.length} ${entry.route.length === 1 ? 'hop' : 'hops'}` : 'Direct route')].filter(Boolean).join(' · ') || 'No route or position';
      row.append(title,detail);
      items.append(row);
    }
    if (!items.childNodes.length) {
      const empty = document.createElement('p');
      empty.className = 'quiet';
      empty.textContent = entries.length ? 'No contacts match your search.' : 'Contacts appear after radio sync.';
      items.append(empty);
    }
    list.replaceChildren(items);
    list.scrollTop = scroll;
    if (focused) Array.from(list.children).find(row => row.value === focused)?.focus({preventScroll:true});
  }

  function render(fit = false) {
    if (!active() || !map) return;
    if (owner !== ownerKey()) {
      owner = ownerKey();
      selection = '';
      scan = result = null;
      fittedContacts = false;
      fit = true;
    }
    const repeaters = state.contacts.filter(contact => contact.type === 2);
    const index = hopIndex(state.contacts,hex);
    const entries = state.contacts.filter(contact => contact.type !== 2).map(contact => ({
      contact, key:hex(contact.publicKey), reported:advertisedPosition(contact), route:contactHopRoute(contact,index,hex)
    }));
    const channels = new Map((state.channels ?? []).map(channel => [`ch:${channel.channelIdx}`,channel.name]));
    entries.push(...heardChannelRoutes(state.messages ?? [],index,channelSender,storedChannelPath,
      key => channels.get(key) || `channel slot ${key.slice(3)}`));
    entries.sort((a,b) => nameOf(a.contact).localeCompare(nameOf(b.contact)));
    const entry = entries.find(item => item.key === selection);
    selection = entry?.key || '';
    drawList(entries);
    nodes.clearLayers();
    routeLayers.clearLayers();
    coverageLayers.clearLayers();
    const extent = L.latLngBounds([]), repeatersExtent = L.latLngBounds([]);
    const own = advertisedPosition(state.self);
    if (own) {
      marker(own,'Your radio',colors.local,7);
    }
    for (const repeater of repeaters) {
      const position = advertisedPosition(repeater);
      if (!position) continue;
      repeatersExtent.extend(position);
      marker(position,`${nameOf(repeater)} · Repeater`,colors.repeater,6);
    }
    for (const item of entries) {
      if (!item.reported) continue;
      extent.extend(item.reported);
      marker(item.reported,`${nameOf(item.contact)} · Advertised position`,colors.contact,item === entry ? 9 : 5,
        () => select(item.key));
    }
    const route = entry?.route;
    const sources = new Map();
    const getSource = (node, local) => {
      if (!sources.has(node)) sources.set(node,terrain.hopCoverageSource(node,local));
      return sources.get(node);
    };
    const hops = route?.map(hop => ({
      position:hop.repeater ? getSource(hop.repeater,false)?.position : null,
      label:hop.repeater ? nameOf(hop.repeater) : `${hop.prefix.toUpperCase()} (${hop.issue})`
    })) || [];
    if (entry) {
      if (route) {
        const positions = [own,...hops.map(hop => hop.position),entry.reported];
        for (const segment of locatedRouteSegments(positions)) {
          L.polyline(segment,{color:'#f5fbff',weight:6,interactive:false}).addTo(routeLayers);
          L.polyline(segment,{color:colors.route,weight:3,dashArray:'6 5',interactive:false}).addTo(routeLayers);
        }
      }
    }
    for (const {source,anchor,raster,entries:heard} of result?.layers ?? []) {
      const names = [...new Set(heard.map(item => nameOf(item.contact)))];
      const label = `${nameOf(anchor)} · Possible reach for ${names.slice(0,12).join(', ')}${names.length > 12 ? ` and ${names.length - 12} more` : ''}`;
      marker(source.position,label,colors.repeater,8);
      L.imageOverlay(raster.url,raster.bounds,{pane:'hop-coverage',interactive:false}).addTo(coverageLayers);
    }
    $('hop-map-name').textContent = entry ? nameOf(entry.contact) : 'Coverage in this map view';
    $('hop-map-route').textContent = route ? ['Your radio',...hops.map(hop => hop.label),nameOf(entry.contact)].join(' → ')
      : entry ? 'No saved route' : 'Saved contact and channel routes';
    $('hop-map-terrain-legend').hidden = !result?.layers.length;
    const hasContacts = extent.isValid();
    if (!extent.isValid()) {
      if (own) repeatersExtent.extend(own);
      extent.extend(repeatersExtent);
    }
    const firstPositions = (hasContacts && !fittedContacts) || (!view?.extent.isValid() && extent.isValid());
    fittedContacts ||= hasContacts;
    view = {extent, groups:groupHopSources(entries,state.self,getSource), options:terrain.hopCoverageOptions()};
    $('hop-map-fit').disabled = !view.extent.isValid();
    if (fit || firstPositions) fitMap();
    updateCalculate();
  }

  function fitMap() {
    if (view?.extent.isValid()) map.fitBounds(view.extent,{padding:[24,24],maxZoom:13});
    else map.setView([52,0],5);
  }

  calculate.onclick = async () => {
    const groups = sourcesInView();
    if (!groups.length || scan) return;
    const {options} = view;
    const job = {owner,progress:'Loading terrain…'};
    scan = job;
    updateCalculate();
    const isCurrent = () => active() && scan === job && ownerKey() === job.owner;
    const progress = message => { if (isCurrent()) status.textContent = job.progress = message; };
    const layers = [], failures = [];
    try {
      for (const [index,group] of groups.entries()) {
        if (!isCurrent()) return;
        const label = `Site ${index + 1}/${groups.length} · ${nameOf(group.anchor)}`;
        progress(`${label} · Loading terrain…`);
        try {
          const raster = await terrainCoverageRaster(group.source,{
            ...options,size:121,possibleOnly:true,isCurrent,
            sample:async points => (await sampleTerrain(points,{isCurrent,onProgress:(done,total) =>
              progress(`${label} · Terrain tiles ${done}/${total}`)})).elevation,
            onProgress:(done,total) => progress(`${label} · Calculating ${Math.round(100 * done / total)}%`)
          });
          layers.push({...group,raster});
        } catch (cause) {
          if (!isCurrent()) return;
          failures.push(cause.message);
        }
      }
      if (!isCurrent()) return;
      const routes = layers.reduce((count,layer) => count + layer.entries.length,0);
      const summary = `Last calculation · ${routes} routes across ${layers.length} sites · ${options.radius / 1000} km radius per site`;
      result = {layers,summary:failures.length ? `${summary}. ${failures.length} failed. ${failures[0]}` : summary};
    } finally {
      if (scan === job) {
        scan = null;
        render();
      }
    }
  };
  cancel.onclick = () => {
    scan = null;
    updateCalculate();
  };
  search.oninput = () => render();
  $('hop-map-fit').onclick = fitMap;
  return {
    visible() {
      if (!map) init();
      map.invalidateSize();
      render(true);
    },
    schedule() {
      if (!active() || frame) return;
      frame = requestAnimationFrame(() => { frame = 0; render(); });
    },
    cancel() { scan = null; }
  };
}
