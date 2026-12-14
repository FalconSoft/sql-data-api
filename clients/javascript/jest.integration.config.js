// The conformance scenario against a running server (see contracts/README.md).
// Run with `npm run test:integration`; it is skipped unless SQLDATAAPI_URL is set.
module.exports = {
  ...require('./jest.config.js'),
  testRegex: ['test[\\\\/].*\\.integration\\.ts$'],
  testTimeout: 60000,
};
