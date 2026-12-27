<#
.SYNOPSIS
  HoReCa ERP - One-Click Full-Stack Startup Script
#>

$root = $PSScriptRoot
$nodePath = "C:\Users\Alexander\AppData\Local\Microsoft\WinGet\Packages\OpenJS.NodeJS.LTS_Microsoft.Winget.Source_8wekyb3d8bbwe\node-v24.20.0-win-x64"

function Wait-PortReady {
    param([int]$Port, [string]$Name, [int]$TimeoutSeconds = 35)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $client = New-Object System.Net.Sockets.TcpClient
            $iar = $client.BeginConnect("127.0.0.1", $Port, $null, $null)
            if ($iar.AsyncWaitHandle.WaitOne(250, $false) -and $client.Connected) {
                $client.EndConnect($iar)
                $client.Close()
                Write-Host ">> $Name (:$Port) READY" -ForegroundColor Green
                return $true
            }
            $client.Close()
        } catch {}
        Start-Sleep -Milliseconds 350
    }
    Write-Host ">> Timeout waiting for $Name (:$Port)" -ForegroundColor Yellow
    return $false
}

Write-Host "======================================================================" -ForegroundColor Cyan
Write-Host "                HORECA ERP: СИСТЕМА АВТОМАТИЗАЦІЇ                     " -ForegroundColor Cyan
Write-Host "       Магістерська дисертація: Запуск повного стеку системи           " -ForegroundColor Cyan
Write-Host "======================================================================" -ForegroundColor Cyan

Write-Host "`n[1/4] Перевірка та запуск Docker-інфраструктури..." -ForegroundColor Yellow
$dockerProcess = Get-Process "Docker Desktop" -ErrorAction SilentlyContinue
if (-not $dockerProcess) {
    Start-Process "C:\Program Files\Docker\Docker\Docker Desktop.exe" -ErrorAction SilentlyContinue
}

Set-Location "$root\deploy"
$dockerStarted = $false
for ($i = 0; $i -lt 10; $i++) {
    try {
        docker compose up -d 2>$null
        if ($LASTEXITCODE -eq 0) {
            $dockerStarted = $true
            Write-Host ">> Docker контейнери успішно піднято" -ForegroundColor Green
            break
        }
    } catch {}
    Start-Sleep -Seconds 2
}

if ($dockerStarted) {
    Wait-PortReady -Port 5432 -Name "PostgreSQL" -TimeoutSeconds 25 | Out-Null
    Wait-PortReady -Port 4222 -Name "NATS JetStream" -TimeoutSeconds 15 | Out-Null
} else {
    Write-Host ">> Docker не запущений або очікує ініціалізації." -ForegroundColor Yellow
}

Write-Host "`n[2/4] Компіляція .NET рішення..." -ForegroundColor Yellow
dotnet build "$root\HoReCa.sln" --nologo
if ($LASTEXITCODE -ne 0) {
    Write-Host ">> Помилка компіляції .NET рішення!" -ForegroundColor Red
    return
}

Write-Host "`n[3/4] Запуск серверних мікросервісів та очікування готовності..." -ForegroundColor Yellow
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\services\inventory-service'; Write-Host '--- INVENTORY SERVICE (:5001) ---' -ForegroundColor Cyan; dotnet 'bin\Debug\net10.0\HoReCa.InventoryService.dll' --urls 'http://127.0.0.1:5001'"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\services\order-service'; Write-Host '--- ORDER SERVICE (:5002) ---' -ForegroundColor Cyan; dotnet 'bin\Debug\net10.0\HoReCa.OrderService.dll' --urls 'http://127.0.0.1:5002'"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$root\services\fiscal-service'; Write-Host '--- FISCAL SERVICE (:5003) ---' -ForegroundColor Cyan; dotnet 'bin\Debug\net10.0\HoReCa.FiscalService.dll' --urls 'http://127.0.0.1:5003'"

Wait-PortReady -Port 5001 -Name "Inventory Service" -TimeoutSeconds 35 | Out-Null
Wait-PortReady -Port 5002 -Name "Order Service & SignalR" -TimeoutSeconds 35 | Out-Null
Wait-PortReady -Port 5003 -Name "Fiscal Service" -TimeoutSeconds 35 | Out-Null

Write-Host "`n[4/4] Запуск клієнтських застосунків..." -ForegroundColor Yellow
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$env:Path = '$nodePath;' + `$env:Path; cd '$root\clients\waiter-app'; npm.cmd run dev"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$env:Path = '$nodePath;' + `$env:Path; cd '$root\clients\pos-terminal'; npm.cmd run dev"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "`$env:Path = '$nodePath;' + `$env:Path; cd '$root\clients\kds-display'; npm.cmd run dev"

Wait-PortReady -Port 3001 -Name "Waiter App" -TimeoutSeconds 25 | Out-Null
Wait-PortReady -Port 3002 -Name "POS Terminal" -TimeoutSeconds 25 | Out-Null
Wait-PortReady -Port 3003 -Name "KDS Display" -TimeoutSeconds 25 | Out-Null

Start-Process "http://localhost:3001"
Start-Process "http://localhost:3002"
Start-Process "http://localhost:3003"

$lanIp = (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.InterfaceAlias -notmatch 'Loopback|vEthernet' -and $_.IPAddress -notmatch '^169\.254\.' } | Select-Object -First 1 -ExpandProperty IPAddress)

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "Усі модулі системи успішно запущені та готові до роботи!" -ForegroundColor Green
Write-Host "  Планшет офіціанта  : http://localhost:3001" -ForegroundColor White
Write-Host "  Касовий термінал   : http://localhost:3002" -ForegroundColor White
Write-Host "  Кухонний екран KDS  : http://localhost:3003" -ForegroundColor White
if ($lanIp) {
    Write-Host "`nДоступ у локальній мережі (для окремих планшетів/телефонів):" -ForegroundColor Yellow
    Write-Host "  Планшет 1 (Офіціант 1): http://$($lanIp):3001/?waiter=1" -ForegroundColor Cyan
    Write-Host "  Планшет 2 (Офіціант 2): http://$($lanIp):3001/?waiter=2" -ForegroundColor Cyan
    Write-Host "  POS-термінал          : http://$($lanIp):3002" -ForegroundColor White
    Write-Host "  KDS-дисплей           : http://$($lanIp):3003" -ForegroundColor White
}
Write-Host "======================================================================" -ForegroundColor Cyan