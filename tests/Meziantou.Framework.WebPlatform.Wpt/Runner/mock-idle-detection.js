// The idle monitor of the Idle Detection tests (idle-detection/resources/idle-detection-helper.js): the runner serves this
// module in place of /resources/chromium/mock-idle-detection.js, the mock of Chromium, which needs MojoJS. It defines the
// same globals (expect(addMonitor).andReturn(), IdleDetectorError), and sets the status of the IdleStateProvider of the
// runner (__wpt_idle_set), which the IdleDetector objects of the library read. The handler given to andReturn() is called at
// once: the state it returns is the status of the provider when the next IdleDetector starts, and monitorPtr.update() of the
// handler changes it. As the states are overridden by the tests (is_overridden_by_devtools), a state with an idle time is an
// idle user, whatever the threshold.

(() => {
  const setState = state => __wpt_idle_set(state.idleTime !== null && state.idleTime !== undefined, !!state.screenLocked);

  const monitor = {
    update(state, isOverriddenByDevTools) {
      setState(state);
    },
  };

  self.IdleDetectorError = { SUCCESS: 0, PERMISSION_DISABLED: 1 };

  self.addMonitor = function addMonitor(threshold, monitorPtr, callback) {
    throw new Error('expected to be overriden by tests');
  };

  self.expect = function (call) {
    return {
      andReturn(callback) {
        Promise.resolve(callback(monitor)).then(result => {
          if (result && result.state) {
            setState(result.state);
          }
        });
      },
    };
  };
})();

export {};
