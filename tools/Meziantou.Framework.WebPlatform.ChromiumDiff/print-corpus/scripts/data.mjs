// The data of module-report.html (see report.mjs)
const carriers = ["Northline", "Coastal Freight", "Ridgeway", "Blue Valley", "Metro Express"];

export const regions = ["North", "South", "East", "West", "Central", "Overseas"].map((name, regionIndex) => ({
  name,
  shipments: carriers.map((carrier, carrierIndex) => ({
    carrier,
    count: 1200 + ((regionIndex * 7 + carrierIndex * 13) % 17) * 311,
    late: 10 + ((regionIndex * 5 + carrierIndex * 3) % 11) * 7,
  })),
}));

export function formatCount(value) {
  return String(value).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
}
