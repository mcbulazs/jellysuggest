#!/bin/sh
# Dev helper: print the suggestions for each argument (logs in as the local test user dev/devpass).
J=http://127.0.0.1:18096
T=$(curl -s -X POST $J/Users/AuthenticateByName -H 'Content-Type: application/json' -H 'Authorization: MediaBrowser Client="dev", Device="cli", DeviceId="cli1", Version="1"' -d '{"Username":"dev","Pw":"devpass"}' | python3 -c 'import json,sys;print(json.load(sys.stdin)["AccessToken"])')
for q in "$@"; do
  printf "%-16s " "$q"
  curl -s -G "$J/JellySuggest/suggest" --data-urlencode "q=$q" -H "Authorization: MediaBrowser Token=\"$T\"" | python3 -c 'import json,sys; print(["%s%s" % (x["Label"], " *" if x["InLibrary"] else "") for x in json.load(sys.stdin)][:6])'
done
