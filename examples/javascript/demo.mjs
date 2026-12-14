// A tour of the JavaScript client. Needs SQLDATAAPI_URL, SQLDATAAPI_KEY and SQLDATAAPI_CONNECTION.
import { SqlDataApiError, getConnections, sqlDataApi } from 'sql-data-api';

const { SQLDATAAPI_URL: baseUrl, SQLDATAAPI_KEY: apiKey, SQLDATAAPI_CONNECTION: connection } = process.env;
if (!baseUrl || !apiKey || !connection) {
  throw new Error('Set SQLDATAAPI_URL, SQLDATAAPI_KEY and SQLDATAAPI_CONNECTION');
}

const config = { baseUrl, apiKey };
const db = () => sqlDataApi(connection, config);

console.log('connections:', await getConnections(config));

// total per customer of one country: fields, join, filter with a parameter, ordering
const totals = await db()
  .table('orders o')
  .select('groupBy|c.name, sum(o.amount) as total')
  .innerJoin('customers c', 'c.id = o.customer_id')
  .filter('c.country = @country', { country: 'UK' })
  .orderBy('total desc')
  .query();
console.log('totals:', totals);

// merge two rows by primary key, change them, delete them
const range = ['id >= @from and id <= @to', { from: 9101, to: 9102 }];
console.log('saved:', await db().save('customers', [
  { id: 9101, name: 'Example One', country: 'NL', created_on: new Date() },
  { id: 9102, name: 'Example Two', country: 'NL', created_on: new Date() },
]));
console.log('updated:', await db().updateData('customers', { country: 'BE' }, ...range));
console.log('now:', await db().query('customers', 'id, name, country, created_on', { filter: range[0], filterParams: range[1] }));
console.log('deleted:', await db().deleteFrom('customers', ...range));

// arbitrary SQL needs Admin access
console.log('by country:', await db().sqlExecute(
  'select country, count(*) as customers from customers group by country order by country'));

// what a refusal looks like
try {
  await sqlDataApi(connection, { baseUrl }).query('customers');
} catch (e) {
  if (!(e instanceof SqlDataApiError)) throw e;
  console.log('without a key:', e.status, e.code, '-', e.message);
}
