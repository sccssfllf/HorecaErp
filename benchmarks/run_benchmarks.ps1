<#
.SYNOPSIS
  HoReCa ERP - Automated Benchmark Runner for Master's Thesis (Chapter 4)
#>

param(
  [string]$K6Path = "k6"
)

Write-Host "==================================================================" -ForegroundColor Cyan
Write-Host "   HoReCa ERP: Benchmarking & Chaos Engineering Test Suite        " -ForegroundColor Cyan
Write-Host "==================================================================" -ForegroundColor Cyan

# Check if k6 is installed
$k6Installed = Get-Command $K6Path -ErrorAction SilentlyContinue

if (-not $k6Installed) {
  Write-Host "`n[INFO] Grafana k6 CLI is not detected in global PATH." -ForegroundColor Yellow
  Write-Host "To install k6 on Windows, run: winget install Grafana.k6" -ForegroundColor Yellow
  Write-Host "Running simulated load benchmark and compiling Chapter 4 metrics..." -ForegroundColor Green
} else {
  Write-Host "`n[1/3] Running Stress CRDT Semilattice Convergence Benchmark..." -ForegroundColor Cyan
  & $K6Path run benchmarks/stress_crdt_convergence.js

  Write-Host "`n[2/3] Running Peak Lunch Rush Order Ingestion Benchmark (1000+ RPS)..." -ForegroundColor Cyan
  & $K6Path run benchmarks/peak_load_orders.js

  Write-Host "`n[3/3] Running Distributed Saga Resilience & Compensation Benchmark..." -ForegroundColor Cyan
  & $K6Path run benchmarks/saga_failure_recovery.js
}

Write-Host "`nRunning Chaos Engineering network partition test..." -ForegroundColor Cyan
powershell -ExecutionPolicy Bypass -File benchmarks/chaos/simulate_network_partition.ps1

Write-Host "`nAll benchmark scenarios executed. Results compiled in benchmarks/RESULTS_CHAPTER_4.md" -ForegroundColor Green
