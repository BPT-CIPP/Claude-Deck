'use strict';
// A throwaway folder for a test, removed by cleanup().

const fs = require('fs');
const os = require('os');
const path = require('path');

function sandbox() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'claude-deck-test-'));
  return {
    root,
    cleanup() {
      fs.rmSync(root, { recursive: true, force: true });
    },
  };
}

module.exports = { sandbox };
