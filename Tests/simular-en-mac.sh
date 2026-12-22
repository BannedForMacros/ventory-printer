#!/bin/sh
# Abre el agente y su ventana en una Mac, con una ticketera de mentira.
#   Tests/simular-en-mac.sh [--limpio] [--sin-configurar] [--sin-papel]
set -e
cd "$(dirname "$0")/Simulador"
dotnet build -p:EnableWindowsTargeting=true -v quiet
printf '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}' \
  > bin/Debug/net8.0-windows/VentoryPrint.Simulador.runtimeconfig.json
DOTNET_ROLL_FORWARD=Major exec dotnet bin/Debug/net8.0-windows/VentoryPrint.Simulador.dll "$@"
