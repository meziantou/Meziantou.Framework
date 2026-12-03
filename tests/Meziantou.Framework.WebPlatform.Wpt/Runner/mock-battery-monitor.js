// The battery monitor of the Battery Status tests (battery-status/resources/battery-status-helpers.js): the runner serves this
// module in place of /resources/chromium/mock-battery-monitor.js, the mock of Chromium, which needs MojoJS. It sets the status
// of the BatteryStatusProvider of the runner (__wpt_battery_set), which the BatteryManager of the library reads.

class MockBatteryMonitor {
  constructor() {
    this.reset();
  }

  start() {
  }

  stop() {
  }

  reset() {
    this.lastKnownStatus_ = null;
    __wpt_battery_set(true, 0, Infinity, 1);
  }

  setBatteryStatus(charging, chargingTime, dischargingTime, level) {
    this.lastKnownStatus_ = { charging, chargingTime, dischargingTime, level };
    __wpt_battery_set(charging, chargingTime, dischargingTime, level);
  }

  verifyBatteryStatus(manager) {
    assert_not_equals(manager, undefined);
    assert_not_equals(this.lastKnownStatus_, null);
    assert_equals(manager.charging, this.lastKnownStatus_.charging);
    assert_equals(manager.chargingTime, this.lastKnownStatus_.chargingTime);
    assert_equals(manager.dischargingTime, this.lastKnownStatus_.dischargingTime);
    assert_equals(manager.level, this.lastKnownStatus_.level);
  }
}

export const mockBatteryMonitor = new MockBatteryMonitor();
