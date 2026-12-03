#!/bin/sh
# Refreshes schema.graphql from Gateway V2, then strips it with tools/strip-schema.cs: its
# descriptions are internal notes. Review the diff before committing.
#
#   COVERGO_V2_URL=https://<v2-gateway-host>/graphql ./DownloadSchema.sh
#
# Most environments only allow introspection to a token carrying the graphqlSchema:read scope.
# Pass one with COVERGO_TOKEN=<access token>; ask CoverGo to grant the scope to your client.
set -eu

: "${COVERGO_V2_URL:?set COVERGO_V2_URL to the V2 gateway URL}"

here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../../.." && pwd)
raw=$(mktemp)
trap 'rm -f "$raw"' EXIT

cd "$root"
dotnet tool restore
if [ -n "${COVERGO_TOKEN:-}" ]; then
  dotnet graphql download "$COVERGO_V2_URL" -f "$raw" --token "$COVERGO_TOKEN"
else
  dotnet graphql download "$COVERGO_V2_URL" -f "$raw"
fi
dotnet run tools/strip-schema.cs -- "$raw" "$here/schema.graphql"
