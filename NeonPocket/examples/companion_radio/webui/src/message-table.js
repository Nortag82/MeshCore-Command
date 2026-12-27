function cell(tag, column, value) {
  const element = document.createElement(tag);
  element.className = `message-cell message-cell-${column}`;
  if (value !== undefined) element.textContent = value;
  return element;
}

const titles = {
  time: 'Time', from: 'From', body: 'Message', snr: 'SNR', route: 'Route', status: 'Status'
};

export function createMessageTable(label, columns) {
  const table = document.createElement('table');
  table.className = 'message-table';
  table.setAttribute('aria-label', label);
  const head = document.createElement('thead');
  const headings = document.createElement('tr');
  for (const column of columns) {
    const heading = cell('th', column, titles[column]);
    heading.scope = 'col';
    headings.append(heading);
  }
  head.append(headings);
  const body = document.createElement('tbody');
  table.append(head, body);
  return {table, body};
}

export function createMessageRow(values) {
  const row = document.createElement('tr');
  const cells = {};
  for (const [column, value] of Object.entries(values)) {
    cells[column] = cell('td', column, value);
    row.append(cells[column]);
  }
  return {row, cells};
}
