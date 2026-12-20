"""Turns a CustomResourceDefinition YAML (Helm template lines are dropped) into the JSON schemas
kubeconform reads: <out>/<kind>_<version>.json (kind lower-case). Used by lint-chart.ps1 to check the
Singleton the chart renders against the Singleton Operator's real CRD."""
import json
import os
import sys

import yaml

source, out = sys.argv[1], sys.argv[2]
with open(source, encoding="utf-8") as f:
    text = "\n".join(line for line in f.read().splitlines() if "{{" not in line)

os.makedirs(out, exist_ok=True)
for doc in yaml.safe_load_all(text):
    if not doc or doc.get("kind") != "CustomResourceDefinition":
        continue
    kind = doc["spec"]["names"]["kind"].lower()
    for version in doc["spec"]["versions"]:
        schema = version["schema"]["openAPIV3Schema"]
        path = os.path.join(out, f"{kind}_{version['name']}.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(schema, f)
        print(f"wrote {path}")
