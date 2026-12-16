// Builds the content of module-report.html from the data of an imported module
import { regions, formatCount } from "./data.mjs";

const report = document.getElementById("report");
for (const region of regions) {
  const section = document.createElement("section");
  const heading = document.createElement("h2");
  heading.textContent = `${region.name}: ${formatCount(region.shipments.reduce((total, shipment) => total + shipment.count, 0))} parcels`;
  section.append(heading);

  const table = document.createElement("table");
  table.createTHead().insertRow().append(...["Carrier", "Parcels", "Late"].map(text => Object.assign(document.createElement("th"), { textContent: text })));
  const body = table.createTBody();
  for (const shipment of region.shipments) {
    const row = body.insertRow();
    row.insertCell().textContent = shipment.carrier;
    row.insertCell().textContent = formatCount(shipment.count);
    row.insertCell().textContent = formatCount(shipment.late);
  }

  section.append(table);
  report.append(section);
}
