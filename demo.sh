#!/usr/bin/env bash
# Ги става измислените примероци во скенер-папката и го печати резултатот.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p data/inbox
cp samples/* data/inbox/
echo "Примероците се во data/inbox. Чекам обработка..."
for i in $(seq 1 60); do
  left=$(find data/inbox -maxdepth 1 -type f ! -name '.*' | wc -l)
  [ "$left" -eq 0 ] && break
  sleep 3
done
curl -s "http://localhost:8080/api/dokumenti?limit=20" | python3 -c '
import json, sys
for r in json.load(sys.stdin)["redovi"]:
    print(f"#{r[\"id\"]:<3} {r[\"statusIme\"]:<12} {r[\"tipIme\"]:<11} {r[\"broj\"] or \"-\":<14} {r[\"izdavac\"] or r[\"originalnoIme\"]}")
'
echo "Excel индекс: data/indeks/indeks.xlsx · Архива: data/arhiva/"
