# Re-derives the 04T catalog and the artifacts/PI15004_* documents from the READONLY reference CXT. Needs Python 3.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$ref = 'docs\PI150-04T_extracted_READONLY.cxt'
$expected = '2776bc4340d8553092a38a118affbe7486d8aa2b72bc42d1ec18b86d7d4d261b'
$got = (Get-FileHash $ref -Algorithm SHA256).Hash.ToLower()
if ($got -ne $expected) { throw "Reference CXT hash differs ($got). Do not regenerate silently - document the difference first." }
$cat = 'src\Propeton.Infrastructure\Plc\plc_tag_catalog.json'
python -I tools\gen_catalog_04t.py $ref $cat legacy-reference\legacy_sysbit_annotations.json
python -I tools\plc_trace_04t.py $ref $cat "$env:TEMP\model04t.json"
python -I tools\gen_docs_04t.py $cat "$env:TEMP\model04t.json" artifacts
Copy-Item artifacts\PI15004_*.md, artifacts\PI15004_TAG_MAP.json docs\ -Force
