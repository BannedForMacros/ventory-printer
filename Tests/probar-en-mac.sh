#!/bin/sh
# Corre las pruebas en una Mac/Linux de desarrollo (en GitHub Actions corren en Windows).
# .NET para escritorio solo existe en Windows: se quita ese requisito del binario de
# pruebas. Lo que toca la cola de Windows o DPAPI no se ejercita aquí.
set -e
cd "$(dirname "$0")/VentoryPrint.Tests"
dotnet build -p:EnableWindowsTargeting=true -v quiet
python3 - <<'PY'
import glob, json
for f in glob.glob('bin/Debug/net8.0-windows/*.runtimeconfig.json'):
    d = json.load(open(f)); o = d['runtimeOptions']
    o.pop('frameworks', None); o['framework'] = {'name': 'Microsoft.NETCore.App', 'version': '8.0.0'}
    json.dump(d, open(f, 'w'))
PY
# Estas dibujan con System.Drawing, que solo existe en Windows.
SOLO_WINDOWS="FullyQualifiedName!~salen_como_imagen&FullyQualifiedName!~La_banda_es_negra&FullyQualifiedName!~La_muestra_de_prueba_en_papel"
DOTNET_ROLL_FORWARD=Major dotnet test --no-build --filter "$SOLO_WINDOWS" "$@"
