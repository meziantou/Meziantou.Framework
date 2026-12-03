// The NFC mock of the Web NFC tests (web-nfc/resources/nfc-helpers.js): the runner serves this module in place of
// /resources/chromium/nfc-mock.js, the mock of Chromium, which needs MojoJS. It defines the same globals (WebNFCTest,
// compareNDEFRecords...), and drives the NfcProvider of the runner (Runner/WptNfc.cs) through the __wpt_nfc_* functions: the
// provider behaves as the MockNFC class of Chromium, and the NDEFReader objects of the library use it.

// Converts JS objects to byte array.
function toByteArray(data) {
  if (data instanceof ArrayBuffer)
    return new Uint8Array(data);
  else if (ArrayBuffer.isView(data))
    return new Uint8Array(data.buffer, data.byteOffset, data.byteLength);

  let byteArray = new Uint8Array(0);
  let tmpData = data;
  if (typeof tmpData === 'object' || typeof tmpData === 'number')
    tmpData = JSON.stringify(tmpData);

  if (typeof tmpData === 'string')
    byteArray = new TextEncoder().encode(tmpData);

  return byteArray;
}

// Converts an NDEFMessage of the library to the structure that the mock of Chromium receives (mojom.NDEFMessage): the records
// whose payload is a message have empty data and a payloadMessage.
function toMojoNDEFMessage(message) {
  return { data: message.records.map(toMojoNDEFRecord) };
}

function toMojoNDEFRecord(record) {
  const mojoRecord = {
    recordType: record.recordType,
    mediaType: record.mediaType,
    id: record.id,
    encoding: record.encoding,
    lang: record.lang,
    data: record.data ? new Uint8Array(record.data.buffer, record.data.byteOffset, record.data.byteLength) : new Uint8Array(0),
  };
  if (record.recordType === 'smart-poster' || record.recordType.includes(':')) {
    const records = record.toRecords();
    if (records)
      mojoRecord.payloadMessage = { data: records.map(toMojoNDEFRecord) };
  }
  return mojoRecord;
}

// Compares NDEFRecords that were provided / received by the mock service.
self.compareNDEFRecords = function(providedRecord, receivedRecord) {
  assert_equals(providedRecord.recordType, receivedRecord.recordType);

  if (providedRecord.id === undefined) {
    assert_equals(null, receivedRecord.id);
  } else {
    assert_equals(providedRecord.id, receivedRecord.id);
  }

  if (providedRecord.mediaType === undefined) {
    assert_equals(null, receivedRecord.mediaType);
  } else {
    assert_equals(providedRecord.mediaType, receivedRecord.mediaType);
  }

  assert_not_equals(providedRecord.recordType, 'empty');

  if (providedRecord.recordType == 'text') {
    assert_equals(
        providedRecord.encoding == null? 'utf-8': providedRecord.encoding,
        receivedRecord.encoding);
    assert_equals(providedRecord.lang == null? 'en': providedRecord.lang,
                  receivedRecord.lang);
  } else {
    assert_equals(null, receivedRecord.encoding);
    assert_equals(null, receivedRecord.lang);
  }

  assert_array_equals(toByteArray(providedRecord.data),
                      new Uint8Array(receivedRecord.data));
}

// Compares NDEFWriteOptions structures that were provided to API and
// received by the mock service.
self.assertNDEFWriteOptionsEqual = function(provided, received) {
  if (provided.overwrite !== undefined)
    assert_equals(provided.overwrite, !!received.overwrite);
  else
    assert_equals(!!received.overwrite, true);
}

// Compares NDEFReaderOptions structures that were provided to API and
// received by the mock service.
self.assertNDEFReaderOptionsEqual = function(provided, received) {
  if (provided.url !== undefined)
    assert_equals(provided.url, received.url);
  else
    assert_equals(received.url, '');

  if (provided.mediaType !== undefined)
    assert_equals(provided.mediaType, received.mediaType);
  else
    assert_equals(received.mediaType, '');

  if (provided.recordType !== undefined) {
    assert_equals(provided.recordType, received.recordType);
  }
}

self.WebNFCTest = (() => {
  class MockNFC {
    constructor() {
      this.reset();
    }

    setHWStatus(status) {
      __wpt_nfc_set('hardwareStatus', status);
    }

    pushedMessage() {
      const message = __wpt_nfc_pushed_message();
      return message === null ? null : toMojoNDEFMessage(message);
    }

    writeOptions() {
      const overwrite = __wpt_nfc_write_overwrite();
      return overwrite === null ? null : { overwrite };
    }

    setPendingPushCompleted(result) {
      __wpt_nfc_set('pushCompleted', result);
    }

    setPendingMakeReadOnlyCompleted(result) {
      __wpt_nfc_set('makeReadOnlyCompleted', result);
    }

    reset() {
      __wpt_nfc_reset();
    }

    // Sets message that is used to deliver NFC reading updates: the records are created as by the NDEFMessage constructor
    // (an empty message is the message of an unformatted tag).
    setReadingMessage(message) {
      __wpt_nfc_read(fake_tag_serial_number, message.records.length === 0 ? null : new NDEFMessage(message));
    }

    // Simulates the device coming in proximity does not expose NDEF technology.
    simulateNonNDEFTagDiscovered() {
      __wpt_nfc_non_ndef_tag();
    }

    setIsFormattedTag(isFormatted) {
      __wpt_nfc_set('isFormattedTag', isFormatted);
    }

    simulateDataTransferFails() {
      __wpt_nfc_set('dataTransferFails', true);
    }

    simulateClosedPipe() {
      __wpt_nfc_set('closedPipe', true);
    }
  }

  let testInternal = {
    initialized: false,
    mockNFC: null
  }

  class NFCTestChromium {
    constructor() {
      Object.freeze(this); // Makes it immutable.
    }

    async initialize() {
      if (testInternal.initialized)
        throw new Error('Call reset() before initialize().');

      // Grant nfc permissions for Chromium testdriver.
      await test_driver.set_permission({ name: 'nfc' }, 'granted');

      if (testInternal.mockNFC == null) {
        testInternal.mockNFC = new MockNFC();
      }
      testInternal.initialized = true;
    }

    // Reuses the nfc mock but resets its state between test runs.
    async reset() {
      if (!testInternal.initialized)
        throw new Error('Call initialize() before reset().');
      testInternal.mockNFC.reset();
      testInternal.initialized = false;

      await new Promise(resolve => setTimeout(resolve, 0));
    }

    getMockNFC() {
      return testInternal.mockNFC;
    }
  }

  return NFCTestChromium;
})();
