#!/usr/bin/env bash
# A tour of the HTTP API with curl. Needs SQLDATAAPI_URL, SQLDATAAPI_KEY and SQLDATAAPI_CONNECTION.
set -euo pipefail

: "${SQLDATAAPI_URL:?set SQLDATAAPI_URL}" "${SQLDATAAPI_KEY:?set SQLDATAAPI_KEY}" "${SQLDATAAPI_CONNECTION:?set SQLDATAAPI_CONNECTION}"
api="$SQLDATAAPI_URL/api/v1/connections"
db="$api/$SQLDATAAPI_CONNECTION"

call() {   # call METHOD URL [JSON]
  local method=$1 url=$2 body=${3-}
  echo "--- $method ${url#"$SQLDATAAPI_URL"}"
  if [ -n "$body" ]; then
    curl -sS -X "$method" "$url" -H "Authorization: Bearer $SQLDATAAPI_KEY" -H "Content-Type: application/json" -d "$body"
  else
    curl -sS -X "$method" "$url" -H "Authorization: Bearer $SQLDATAAPI_KEY"
  fi
  echo
}

call GET "$api"
call GET "$db/metadata/customers?include=fields,primaryKeys"

# total per customer of one country: fields, join, filter with a parameter, ordering
call POST "$db/query/orders" '{
  "mainTableAlias": "o",
  "select": "groupBy|c.name, sum(o.amount) as total",
  "tablesJoin": [{ "joinType": "InnerJoin", "tableName": "customers", "tableAlias": "c", "joinCondition": "c.id = o.customer_id" }],
  "filterString": "c.country = @country",
  "filterParameters": { "country": "UK" },
  "orderBy": "total desc"
}'

# merge two rows by primary key, change them, delete them
call POST "$db/save/customers" '{ "tableData": { "fieldNames": ["id", "name", "country"], "rows": [[9001, "Example One", "NL"], [9002, "Example Two", "NL"]] } }'
call POST "$db/update/customers" '{ "updateProperties": { "country": "BE" }, "filter": { "filterString": "id >= @from and id <= @to", "filterParameters": { "from": 9001, "to": 9002 } } }'
call POST "$db/delete/customers" '{ "filterString": "id >= @from and id <= @to", "filterParameters": { "from": 9001, "to": 9002 } }'

# arbitrary SQL needs Admin access
call POST "$db/execute" '{ "commandType": "Text", "sql": "select country, count(*) as customers from customers group by country order by country" }'

# what a refusal looks like
echo "--- without a key"
curl -sS "$db/query/customers"
echo
