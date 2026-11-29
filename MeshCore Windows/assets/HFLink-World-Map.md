# HFLink world map data

The bundled `hflink-world-countries.json` uses Natural Earth’s public-domain [1:50m Admin 0 map units](https://www.naturalearthdata.com/downloads/50m-cultural-vectors/50m-admin-0-details/). The data distinguishes Scotland, England, Wales and Northern Ireland and includes separately labelled territories. Boundaries follow Natural Earth’s default de facto dataset.

The source is [the Natural Earth v5.1.2 GeoJSON](https://github.com/nvkelso/natural-earth-vector/blob/v5.1.2/geojson/ne_50m_admin_0_map_units.geojson). Pass the downloaded file to `node "MeshCore Windows/Build-HfWorldMap.mjs" <file>` to regenerate the bundled asset. The script checks the source hash, keeps the names, label positions, minimum zoom and colour codes, and rounds coordinates to four decimal places.
