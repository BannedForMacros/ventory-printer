<#
  Prueba el VentoryPrint.exe YA COMPILADO en un Windows de verdad, como en una caja:
  instala una impresora, viene de una configuración de la 1.5, imprime, permite una
  caja, cancela, y se actualiza (una versión buena y una mala que debe deshacerse).
  La corre GitHub Actions antes de publicar. No la corras en la PC de un cliente:
  reemplaza la configuración de VentoryPrint.
    ./prueba-real.ps1 -Exe VentoryPrint.exe -ExeNuevo nuevo\VentoryPrint.exe -VersionNueva 99.0.0
#>
param([string]$Exe, [string]$ExeNuevo, [string]$VersionNueva)
$ErrorActionPreference = "Stop"
$base = "http://127.0.0.1:9111"
$datos = "$env:APPDATA\VentoryPrint"
$inst = "$env:RUNNER_TEMP\caja"
$fallas = 0
function Comprobar($que, $si) { if ($si) { Write-Host "  ok   $que" } else { Write-Host "  FALLA $que" -ForegroundColor Red; $script:fallas++ } }
function Estado { try { Invoke-RestMethod "$base/status" -TimeoutSec 3 } catch { $null } }
function EsperarHasta([scriptblock]$c, $seg = 40) { for ($i = 0; $i -lt $seg * 2; $i++) { if (& $c) { return $true }; Start-Sleep -Milliseconds 500 }; $false }
function Cerrar { Get-Process VentoryPrint* -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2 }
function Imprimir($token, $empresa, $copias = 1, $origen = "https://ventorypos.macsoftperu.com") {
  $b = @{ token = $token; copias = $copias; abrirCajon = $true; puntoVenta = @{ empresa = $empresa; caja = "Caja 1" }; documento = @{ numero = "V-0001" }
          items = @(@{ cant = 1; desc = "Cemento"; precio = 28.5; importe = 28.5 }); totales = @{ total = 28.5 } } | ConvertTo-Json -Depth 5
  $r = Invoke-WebRequest "$base/print" -Method Post -Body $b -ContentType "application/json" -Headers @{ Origin = $origen } -SkipHttpErrorCheck
  @{ codigo = $r.StatusCode; datos = ($r.Content | ConvertFrom-Json) }
}
$norte = "a1b2c3d4" * 5; $sur = "f0e1d2c3" * 5

Write-Host "== Preparar una PC con la configuración de la 1.5 =="
Add-PrinterPort -Name "$env:RUNNER_TEMP\salida.prn" -ErrorAction SilentlyContinue
Add-PrinterDriver -Name "Generic / Text Only"
Add-Printer -Name "Ticketera" -DriverName "Generic / Text Only" -PortName "$env:RUNNER_TEMP\salida.prn"
New-Item -ItemType Directory -Force $datos, $inst | Out-Null
Copy-Item $Exe "$inst\VentoryPrint.exe" -Force
Add-Type -AssemblyName System.Security
$cifrado = [Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($norte), $null, "CurrentUser"))
@{ PrinterName = "Ticketera"; Port = 9111; Host = "127.0.0.1"; TokensProtectedBase64 = @($cifrado); ImpresorasExtra = @(); ColName = 26; ColQty = 5; ColPu = 8; ColSub = 9 } |
  ConvertTo-Json | Set-Content "$datos\config.json"

Write-Host "== Abrir e imprimir =="
Start-Process "$inst\VentoryPrint.exe"          # a mano, sin --autostart: antes quedaba detenido
Comprobar "Al abrirlo a mano queda listo para imprimir" (EsperarHasta { Estado })
$e = Estado
Comprobar "Conserva la ticketera y la caja de la 1.5" ($e.impresora -eq "Ticketera" -and $e.tokensConfigurados -eq 1)
$r = Imprimir $norte "Norte" 2
Comprobar "Imprime 2 copias en la cola de Windows" ($r.codigo -eq 200 -and $r.datos.trabajos.Count -eq 2)
Comprobar "El ticket llegó a la impresora" (EsperarHasta { (Get-Item "$env:RUNNER_TEMP\salida.prn" -ErrorAction SilentlyContinue).Length -gt 100 })
Comprobar "Una caja desconocida pide permiso" ((Imprimir $sur "Sur").datos.codigo -eq "pide_permiso")
Comprobar "Una web ajena no hace aparecer avisos" ((Imprimir ("9" * 40) "Falsa" 1 "https://otra.com").datos.codigo -eq "caja_no_permitida")

Write-Host "== Ventana =="
Start-Sleep 8
$p = Get-Process VentoryPrint | Select-Object -First 1
Comprobar "La ventana está abierta" ($p.MainWindowTitle -eq "VentoryPrint")
Comprobar "Usa la ventana nueva (WebView2)" ([bool](Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" | Where-Object { $_.CommandLine -like "*VentoryPrint*" }))
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$pant = [Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object Drawing.Bitmap $pant.Width, $pant.Height
[Drawing.Graphics]::FromImage($bmp).CopyFromScreen(0, 0, 0, 0, $bmp.Size)
$bmp.Save("$env:RUNNER_TEMP\ventana.png")
Start-Process "$inst\VentoryPrint.exe"; Start-Sleep 5
Comprobar "Abrirlo dos veces deja uno solo" ((Get-Process VentoryPrint).Count -eq 1)

Write-Host "== Cancelar =="
$h = @{ "X-Ventory-Token" = $norte }
Suspend-PrintJob -PrinterName "Ticketera" -ID 99999 -ErrorAction SilentlyContinue
(Get-CimInstance Win32_Printer -Filter "Name='Ticketera'" | Invoke-CimMethod -MethodName Pause) | Out-Null
$null = Imprimir $norte "Norte" 2
Comprobar "Con la impresora en pausa los tickets esperan" ((Invoke-RestMethod "$base/cola" -Headers $h).trabajos.Count -eq 2)
$c = Invoke-RestMethod "$base/cola/cancelar-todo" -Method Post -Headers $h -ContentType "application/json" -Body '{"impresora":"Ticketera"}'
Comprobar "Se cancelan los dos" ($c.cancelados -eq 2)
Comprobar "Quedan «cancelado» en el historial" ((Invoke-RestMethod "$base/historial" -Headers $h).registros[0].estado -eq "cancelado")
(Get-CimInstance Win32_Printer -Filter "Name='Ticketera'" | Invoke-CimMethod -MethodName Resume) | Out-Null

Write-Host "== Actualizar =="
$id = (Get-Process VentoryPrint).Id
Copy-Item $ExeNuevo "$env:TEMP\nuevo.exe" -Force
Start-Process "$env:TEMP\nuevo.exe" -ArgumentList "--apply-update", "`"$inst\VentoryPrint.exe`"", $id
Comprobar "Cierra la anterior y abre la nueva" (EsperarHasta { (Estado).version -eq $VersionNueva } 90)
Comprobar "Sigue imprimiendo con la misma caja" ((Imprimir $norte "Norte").codigo -eq 200)
Comprobar "Guardó la versión anterior" (Test-Path "$inst\VentoryPrint.anterior.exe")
Start-Sleep 5

Write-Host "== Una versión que no arranca se deshace =="
# Se ocupa el puerto apenas se cierre: la versión instalada no puede quedar lista.
Cerrar
Copy-Item $Exe "$inst\VentoryPrint.exe" -Force
$antes = (Get-FileHash "$inst\VentoryPrint.exe").Hash
$l = [Net.HttpListener]::new(); $l.Prefixes.Add("http://127.0.0.1:9111/"); $l.Start()
$ap = Start-Process "$env:TEMP\nuevo.exe" -ArgumentList "--apply-update", "`"$inst\VentoryPrint.exe`"", 0 -PassThru
$null = $ap.WaitForExit(180000)
$l.Stop(); $l.Close()
Comprobar "Vuelve a la versión anterior" ((Get-FileHash "$inst\VentoryPrint.exe").Hash -eq $antes)
Comprobar "Recuerda que esa versión falló" ((Get-Content "$datos\actualizacion.json" -Raw | ConvertFrom-Json).Fallidas -contains $VersionNueva)
Comprobar "Y vuelve a imprimir sola" (EsperarHasta { (Estado).version -and (Estado).version -ne $VersionNueva } 100)

Write-Host "== Celulares por wifi: red y Firewall =="
Cerrar
$instalado = "$inst\VentoryPrint.exe"; $regla = "VentoryPrint (red local)"
function PonerHost($h) { $c = Get-Content "$datos\config.json" -Raw | ConvertFrom-Json; $c.Host = $h; $c | ConvertTo-Json -Depth 6 | Set-Content "$datos\config.json" }
function Regla { Get-NetFirewallRule -DisplayName $regla -ErrorAction SilentlyContinue }
function EstadoRed { $f = "$env:RUNNER_TEMP\red.txt"; Start-Process $instalado -ArgumentList "--autostart-status" -Wait -RedirectStandardOutput $f; Get-Content $f -Raw }
PonerHost "+"
Comprobar "Avisa que falta el Firewall" ((EstadoRed) -like "*Firewall: Falta*")
$i = Start-Process $instalado -ArgumentList "--install-autostart-elevated", "--silencioso" -PassThru
$sola = $i.WaitForExit(60000)
Comprobar "Se prepara sin pedir otro clic" ($sola -and $i.ExitCode -eq 0)
$r = @(Regla)
Comprobar "Deja una sola regla, encendida y de entrada" ($r.Count -eq 1 -and $r[0].Enabled -eq "True" -and $r[0].Direction -eq "Inbound" -and $r[0].Action -eq "Allow")
Comprobar "Solo el puerto 9111 y solo la red local" (($r[0] | Get-NetFirewallPortFilter).LocalPort -eq "9111" -and ($r[0] | Get-NetFirewallAddressFilter).RemoteAddress -eq "LocalSubnet")
Comprobar "Y lo reconoce abierto" ((EstadoRed) -like "*Firewall: Abierto*")
Remove-NetFirewallRule -DisplayName $regla
Start-Process $instalado -ArgumentList "--autostart"
Comprobar "Una PC que ya usaba la red se arregla sola al abrir" (EsperarHasta { Regla })
$ip = (Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway } | Select-Object -First 1).IPv4Address.IPAddress
Comprobar "Responde por la dirección de la red ($ip)" (EsperarHasta { try { (Invoke-RestMethod "http://${ip}:9111/status" -TimeoutSec 3).ok } catch { $false } })
Cerrar
PonerHost "127.0.0.1"
Start-Process $instalado -ArgumentList "--autostart"
Comprobar "Al apagar la red se retira la regla" (EsperarHasta { -not (Regla) })

Cerrar
Get-ChildItem "$env:LOCALAPPDATA\VentoryPrint\logs\*.log" -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "---- $($_.Name)"; Get-Content $_ -Tail 60 }
if ($fallas) { throw "$fallas comprobación(es) fallaron" }
Write-Host "Todo bien."
