#!/bin/sh
# Refreshes schema.graphql from Gateway V1, then strips it with tools/strip-schema.cs: the raw
# schema does not generate, and its descriptions are internal notes. Review the diff before committing.
#
#   COVERGO_V1_URL=https://<v1-gateway-host>/graphql ./DownloadSchema.sh
#
# Most environments only allow introspection to a token carrying the graphqlSchema:read scope.
# Pass one with COVERGO_TOKEN=<access token>; ask CoverGo to grant the scope to your client.
set -eu

: "${COVERGO_V1_URL:?set COVERGO_V1_URL to the V1 gateway URL}"

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../../.." && pwd)
raw=$(mktemp)
trap 'rm -f "$raw"' EXIT

cd "$root"
dotnet tool restore
if [ -n "${COVERGO_TOKEN:-}" ]; then
  dotnet graphql download "$COVERGO_V1_URL" -f "$raw" --token "$COVERGO_TOKEN"
else
  dotnet graphql download "$COVERGO_V1_URL" -f "$raw"
fi
dotnet run tools/strip-schema.cs -- "$raw" "$here/schema.graphql"
