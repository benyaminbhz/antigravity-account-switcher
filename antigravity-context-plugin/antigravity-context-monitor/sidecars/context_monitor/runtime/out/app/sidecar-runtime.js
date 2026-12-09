'use strict';
const bundle = require('./sidecar-bundle.js');
module.exports = Object.assign({}, bundle.runtime, { ACM_REAL_PROVIDER: bundle.ACM_REAL_PROVIDER === true, ACM_BUILD_ID: "a2e54d0f477f62f8", ACM_VERSION: "1.18.5" });
