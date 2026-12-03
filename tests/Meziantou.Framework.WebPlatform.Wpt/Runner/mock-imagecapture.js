// The platform image capture of the Image Capture tests (mediacapture-image/resources/imagecapture-helpers.js): the runner
// serves this module in place of /resources/chromium/mock-imagecapture.js, the mock of Chromium, which needs MojoJS. It
// defines the same ImageCaptureTest class. The state of the mock (the capabilities and the current values of the camera,
// with the numbers of the Mojo enumerations of Chromium) is held by the runner (Runner/WptImageCapture.cs, through the
// __wpt_imagecapture_* functions): the camera of getUserMedia() takes its properties from it, the settings that the
// library applies to the camera are the options of the mock, and the photos of ImageCapture come from it. The permission
// to control the pan, the tilt and the zoom is checked by the library, so the state always has them.

// MeteringMode: NONE, MANUAL, SINGLE_SHOT, CONTINUOUS; FillLightMode: OFF, AUTO, FLASH; RedEyeReduction: NEVER, ALWAYS,
// CONTROLLABLE; BackgroundBlurMode: OFF, BLUR
const initialState = () => ({
  supportedWhiteBalanceModes: [2, 3],
  currentWhiteBalanceMode: 3,
  supportedExposureModes: [1, 2, 3],
  currentExposureMode: 1,
  supportedFocusModes: [1, 2],
  currentFocusMode: 1,
  pointsOfInterest: [{ x: 0.4, y: 0.6 }],

  exposureCompensation: { min: -200.0, max: 200.0, current: 33.0, step: 33.0 },
  exposureTime: { min: 100.0, max: 100000.0, current: 1000.0, step: 100.0 },
  colorTemperature: { min: 2500.0, max: 6500.0, current: 6000.0, step: 1000.0 },
  iso: { min: 100.0, max: 12000.0, current: 400.0, step: 1.0 },

  brightness: { min: 1.0, max: 10.0, current: 5.0, step: 1.0 },
  contrast: { min: 2.0, max: 9.0, current: 5.0, step: 1.0 },
  saturation: { min: 3.0, max: 8.0, current: 6.0, step: 1.0 },
  sharpness: { min: 4.0, max: 7.0, current: 7.0, step: 1.0 },

  focusDistance: { min: 1.0, max: 10.0, current: 3.0, step: 1.0 },

  pan: { min: 0.0, max: 10.0, current: 5.0, step: 2.0 },
  tilt: { min: 0.0, max: 10.0, current: 5.0, step: 2.0 },
  zoom: { min: 0.0, max: 10.0, current: 5.0, step: 5.0 },

  supportsTorch: true,
  torch: false,

  redEyeReduction: 2,
  height: { min: 240.0, max: 2448.0, current: 240.0, step: 2.0 },
  width: { min: 320.0, max: 3264.0, current: 320.0, step: 3.0 },
  fillLightMode: [1, 2],

  supportedBackgroundBlurModes: [0, 1],
  backgroundBlurMode: 0,
  supportedFaceFramingModes: [],
  supportedEyeGazeCorrectionModes: [],
  supportedBackgroundSegmentationMaskStates: [],
});

self.ImageCaptureTest = (() => {
  class MockImageCapture {
    constructor() {
      __wpt_imagecapture_reset(JSON.stringify(initialState()));
    }

    reset() {
      __wpt_imagecapture_reset(null);
    }

    // A copy of the state: the tests change the capabilities of the camera by setting its members
    state() {
      return new Proxy(JSON.parse(__wpt_imagecapture_state()), {
        set(target, name, value) {
          target[name] = value;
          __wpt_imagecapture_set(String(name), value === undefined ? undefined : JSON.stringify(value));
          return true;
        },
      });
    }

    options() {
      const options = __wpt_imagecapture_options();
      return options === null ? null : JSON.parse(options);
    }
  }

  let testInternal = { initialized: false, mockImageCapture: null };

  class ImageCaptureTestChromium {
    constructor() {
      Object.freeze(this);
    }

    initialize() {
      if (testInternal.initialized)
        throw new Error('Call reset() before initialize().');

      testInternal.mockImageCapture = new MockImageCapture();
      testInternal.initialized = true;
    }

    async reset() {
      if (!testInternal.initialized)
        throw new Error('Call initialize() before reset().');

      testInternal.mockImageCapture.reset();
      testInternal.mockImageCapture = null;
      testInternal.initialized = false;
      await new Promise(resolve => setTimeout(resolve, 0));
    }

    mockImageCapture() {
      return testInternal.mockImageCapture;
    }
  }

  return ImageCaptureTestChromium;
})();
