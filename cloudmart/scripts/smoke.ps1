#requires -Version 5.1
<#
.SYNOPSIS
    End-to-end smoke test for the CloudMart lab.

.DESCRIPTION
    Exercises the public API through the gateway: authentication, catalog,
    MongoDB query explain, order creation + idempotency, notifications,
    admin statistics and chaos injection/reset.

.EXAMPLE
    pwsh -File scripts/smoke.ps1

.EXAMPLE
    pwsh -File scripts/smoke.ps1 -GatewayUrl http://localhost:8080 -SkipChaos
#>
[CmdletBinding()]
param(
    [string]$GatewayUrl = $(if ($env:GATEWAY_URL) { $env:GATEWAY_URL } else { 'http://localhost:8080' }),
    [string]$AdminEmail = $(if ($env:ADMIN_EMAIL) { $env:ADMIN_EMAIL } else { 'admin@cloudmart.local' }),
    [string]$AdminPassword = $(if ($env:SMOKE_ADMIN_PASSWORD) { $env:SMOKE_ADMIN_PASSWORD } elseif ($env:SEED_ADMIN_PASSWORD) { $env:SEED_ADMIN_PASSWORD } else { 'Admin123!' }),
    [string]$CustomerEmail = $(if ($env:CUSTOMER_EMAIL) { $env:CUSTOMER_EMAIL } else { 'customer@cloudmart.local' }),
    [string]$CustomerPassword = $(if ($env:SMOKE_CUSTOMER_PASSWORD) { $env:SMOKE_CUSTOMER_PASSWORD } elseif ($env:SEED_CUSTOMER_PASSWORD) { $env:SEED_CUSTOMER_PASSWORD } else { 'Customer123!' }),
    [switch]$SkipChaos
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$script:BaseUrl = $GatewayUrl.TrimEnd('/')
$script:Checks = 0
$script:Failures = 0
$script:AdminToken = $null
$script:CustomerToken = $null
$script:Client = [System.Net.Http.HttpClient]::new()
$script:Client.Timeout = [TimeSpan]::FromSeconds(90)

function Write-Header([string]$Text) {
    Write-Host ''
    Write-Host "== $Text" -ForegroundColor Cyan
}

function Assert-Status($Response, [int[]]$Expected, [string]$Label) {
    if ($Expected -notcontains $Response.Status) {
        throw "$Label expected HTTP $($Expected -join ' or ') but got $($Response.Status). Body: $($Response.Body)"
    }
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) {
        throw $Message
    }
}

function Test-Step {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][scriptblock]$Action
    )

    $script:Checks++
    Write-Host ("  [{0:D2}] {1} ... " -f $script:Checks, $Name) -NoNewline
    try {
        & $Action
        Write-Host 'PASS' -ForegroundColor Green
    }
    catch {
        $script:Failures++
        Write-Host 'FAIL' -ForegroundColor Red
        Write-Host "       $($_.Exception.Message)" -ForegroundColor Red
    }
}

function Invoke-Api {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Path,
        $Body = $null,
        [string]$Token = $null,
        [hashtable]$ExtraHeaders = $null
    )

    $request = [System.Net.Http.HttpRequestMessage]::new(
        [System.Net.Http.HttpMethod]::new($Method.ToUpperInvariant()),
        "$script:BaseUrl$Path")

    if (-not [string]::IsNullOrWhiteSpace($Token)) {
        $request.Headers.Authorization =
            [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token)
    }

    if ($null -ne $ExtraHeaders) {
        foreach ($key in $ExtraHeaders.Keys) {
            [void]$request.Headers.TryAddWithoutValidation($key, [string]$ExtraHeaders[$key])
        }
    }

    if ($null -ne $Body) {
        $json = if ($Body -is [string]) { $Body } else { $Body | ConvertTo-Json -Depth 10 -Compress }
        $request.Content = [System.Net.Http.StringContent]::new(
            $json, [System.Text.Encoding]::UTF8, 'application/json')
    }

    try {
        $response = $script:Client.SendAsync($request).GetAwaiter().GetResult()
        $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $headers = @{}
        foreach ($header in $response.Headers) {
            $headers[$header.Key] = ($header.Value -join ', ')
        }
        foreach ($header in $response.Content.Headers) {
            $headers[$header.Key] = ($header.Value -join ', ')
        }

        $jsonResult = $null
        if (-not [string]::IsNullOrWhiteSpace($content)) {
            try { $jsonResult = $content | ConvertFrom-Json } catch { $jsonResult = $null }
        }

        [pscustomobject]@{
            Status  = [int]$response.StatusCode
            Json    = $jsonResult
            Body    = $content
            Headers = $headers
        }
    }
    finally {
        if ($null -ne $response) { $response.Dispose() }
        $request.Dispose()
    }
}

function Reset-Chaos {
    if ([string]::IsNullOrWhiteSpace($script:AdminToken)) { return }

    foreach ($service in @('catalog', 'orders', 'payments', 'notifications')) {
        try {
            Invoke-Api -Method DELETE -Path "/api/ops/$service/chaos" -Token $script:AdminToken | Out-Null
        }
        catch {
            Write-Warning "Could not reset chaos for ${service}: $($_.Exception.Message)"
        }
    }
}

Write-Host 'CloudMart smoke test' -ForegroundColor White
Write-Host "Gateway: $script:BaseUrl"

try {
    Write-Header 'Platform health'
    Test-Step 'gateway readiness endpoint returns 200' {
        $result = Invoke-Api -Method GET -Path '/health/ready'
        Assert-Status $result @(200) 'Gateway readiness'
    }

    Write-Header 'Authentication'
    Test-Step 'admin can sign in' {
        $result = Invoke-Api -Method POST -Path '/api/auth/login' -Body @{
            email = $AdminEmail; password = $AdminPassword
        }
        Assert-Status $result @(200) 'Admin login'
        Assert-True (-not [string]::IsNullOrWhiteSpace($result.Json.accessToken)) 'Admin login returned no access token.'
        $script:AdminToken = $result.Json.accessToken
    }

    Test-Step 'customer can sign in' {
        $result = Invoke-Api -Method POST -Path '/api/auth/login' -Body @{
            email = $CustomerEmail; password = $CustomerPassword
        }
        Assert-Status $result @(200) 'Customer login'
        Assert-True (-not [string]::IsNullOrWhiteSpace($result.Json.accessToken)) 'Customer login returned no access token.'
        $script:CustomerToken = $result.Json.accessToken
    }

    Test-Step 'customer token resolves to the seeded account' {
        $result = Invoke-Api -Method GET -Path '/api/auth/me' -Token $script:CustomerToken
        Assert-Status $result @(200) 'GET /api/auth/me'
        Assert-True ($result.Json.email -eq $CustomerEmail) "Expected $CustomerEmail but got $($result.Json.email)."
    }

    Write-Header 'Catalog and query lab'
    $script:Products = $null
    Test-Step 'catalog returns a page of products' {
        $result = Invoke-Api -Method GET -Path '/api/products?page=1&pageSize=50&mode=optimized'
        Assert-Status $result @(200) 'Catalog list'
        Assert-True ($null -ne $result.Json.items) 'Catalog response has no items.'
        $script:Products = @($result.Json.items)
        Assert-True ($script:Products.Count -gt 0) 'Catalog is empty; wait for seeding to finish.'
    }

    Test-Step 'catalog category aggregation works' {
        $result = Invoke-Api -Method GET -Path '/api/products/categories'
        Assert-Status $result @(200) 'Catalog categories'
        Assert-True (@($result.Json).Count -gt 0) 'Catalog returned no categories.'
    }

    Test-Step 'query lab exposes optimized and naive plans' {
        $optimized = Invoke-Api -Method GET -Path '/api/products/lab/explain?mode=optimized&search=Headphones&pageSize=5' -Token $script:AdminToken
        Assert-Status $optimized @(200) 'Optimized explain'

        $naive = Invoke-Api -Method GET -Path '/api/products/lab/explain?mode=naive&search=Headphones&pageSize=5' -Token $script:AdminToken
        Assert-Status $naive @(200) 'Naive explain'

        Write-Host ("`n       optimized docsExamined={0}, keysExamined={1}, took={2}ms" -f `
            $optimized.Json.totalDocsExamined, $optimized.Json.totalKeysExamined, $optimized.Json.executionTimeMillis) -NoNewline
        Write-Host ("`n       naive     docsExamined={0}, keysExamined={1}, took={2}ms" -f `
            $naive.Json.totalDocsExamined, $naive.Json.totalKeysExamined, $naive.Json.executionTimeMillis)

        Assert-True ($naive.Json.totalDocsExamined -gt $optimized.Json.totalDocsExamined) `
            'The naive regex plan did not examine more documents than the text-index plan. Run the catalog seed first.'
        Assert-True (($optimized.Json.planStages -join ' ') -match 'IXSCAN|TEXT') `
            "The optimized plan does not contain an IXSCAN/TEXT stage: $($optimized.Json.planStages -join ' -> ')"
    }

    Write-Header 'Order and notification flow'
    $script:Order = $null
    $script:OrderKey = "smoke-$([guid]::NewGuid().ToString('N'))"

    Test-Step 'a purchasable product is available' {
        $product = $script:Products | Where-Object { $_.stock -gt 0 } | Select-Object -First 1
        if ($null -eq $product) {
            $suffix = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            $created = Invoke-Api -Method POST -Path '/api/products' -Token $script:AdminToken -Body @{
                sku         = "SMOKE-$suffix"
                name        = "Smoke Test Product $suffix"
                description = 'Created by scripts/smoke.ps1 because the seeded catalog had no stock.'
                category    = 'Accessories'
                brand       = 'CloudMart'
                price       = 49.99
                stock       = 100
                tags        = @('smoke-test')
            }
            Assert-Status $created @(201) 'Create smoke product'
            $product = $created.Json
        }
        $script:Product = $product
    }

    Test-Step 'order creation returns 201 and a trace id' {
        $result = Invoke-Api -Method POST -Path '/api/orders' -Token $script:CustomerToken `
            -ExtraHeaders @{ 'Idempotency-Key' = $script:OrderKey } `
            -Body @{ productId = $script:Product.id; quantity = 1 }
        Assert-Status $result @(201) 'Create order'
        Assert-True (-not [string]::IsNullOrWhiteSpace($result.Json.id)) 'Order response has no id.'
        Assert-True ($result.Json.status -eq 'Confirmed') "Expected Confirmed but got $($result.Json.status)."
        $script:Order = $result.Json
        Write-Host ("`n       order={0} trace={1}" -f $result.Json.id, $result.Json.traceId)
    }

    Test-Step 'replaying the same Idempotency-Key returns the same order' {
        $result = Invoke-Api -Method POST -Path '/api/orders' -Token $script:CustomerToken `
            -ExtraHeaders @{ 'Idempotency-Key' = $script:OrderKey } `
            -Body @{ productId = $script:Product.id; quantity = 1 }
        Assert-Status $result @(200) 'Replay order'
        Assert-True ($result.Json.id -eq $script:Order.id) 'Idempotent replay created a different order.'
    }

    Test-Step 'order can be read back by id' {
        $result = Invoke-Api -Method GET -Path "/api/orders/$($script:Order.id)" -Token $script:CustomerToken
        Assert-Status $result @(200) 'Read order'
        Assert-True ($result.Json.id -eq $script:Order.id) 'Read order returned the wrong id.'
    }

    Test-Step 'admin order statistics include the new order' {
        $result = Invoke-Api -Method GET -Path '/api/orders/admin/stats' -Token $script:AdminToken
        Assert-Status $result @(200) 'Order stats'
        Assert-True ($result.Json.totalOrders -ge 1) 'Admin stats reports zero orders.'
        Write-Host ("`n       total={0} today={1} outboxPending={2} revenue={3}" -f `
            $result.Json.totalOrders, $result.Json.ordersToday, $result.Json.pendingOutbox, $result.Json.revenue)
    }

    Test-Step 'the outbox message becomes a notification' {
        $notification = $null
        for ($attempt = 1; $attempt -le 30; $attempt++) {
            $result = Invoke-Api -Method GET -Path '/api/notifications?page=1&pageSize=20' -Token $script:CustomerToken
            Assert-Status $result @(200) 'List notifications'
            $notification = @($result.Json.items) | Where-Object { $_.orderId -eq $script:Order.id } | Select-Object -First 1
            if ($null -ne $notification) { break }
            Start-Sleep -Seconds 1
        }

        Assert-True ($null -ne $notification) 'No notification arrived within 30 seconds. Check RabbitMQ and the Notifications consumer.'
        $script:Notification = $notification
        Write-Host ("`n       notification={0} title='{1}'" -f $notification.id, $notification.title)
    }

    Test-Step 'notification can be marked as read' {
        $before = Invoke-Api -Method GET -Path '/api/notifications/unread-count' -Token $script:CustomerToken
        Assert-Status $before @(200) 'Unread count before'

        $read = Invoke-Api -Method POST -Path "/api/notifications/$($script:Notification.id)/read" -Token $script:CustomerToken
        Assert-Status $read @(200) 'Mark notification read'
        Assert-True ($null -ne $read.Json.readAt) 'Marking a notification read returned no readAt timestamp.'

        $after = Invoke-Api -Method GET -Path '/api/notifications/unread-count' -Token $script:CustomerToken
        Assert-Status $after @(200) 'Unread count after'
        Assert-True ($after.Json.unread -le $before.Json.unread) 'Unread count increased after marking a notification read.'
    }

    if (-not $SkipChaos) {
        Write-Header 'Chaos engineering'
        Test-Step 'catalog latency preset is visible and enforced' {
            $applied = Invoke-Api -Method POST -Path '/api/ops/catalog/chaos' -Token $script:AdminToken -Body @{ preset = 'latency-2s' }
            Assert-Status $applied @(200) 'Apply catalog latency'
            Assert-True ($applied.Json.preset -eq 'latency-2s') "Unexpected chaos preset: $($applied.Json.preset)."

            $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
            $result = Invoke-Api -Method GET -Path '/api/products?page=1&pageSize=1'
            $stopwatch.Stop()

            Assert-Status $result @(200) 'Catalog request under latency'
            Assert-True ($result.Headers['X-Chaos-Injected'] -eq 'latency') 'Response did not include X-Chaos-Injected: latency.'
            Assert-True ($stopwatch.Elapsed.TotalSeconds -ge 1.7) `
                "Expected at least 1.7s of injected latency but observed $([math]::Round($stopwatch.Elapsed.TotalSeconds, 2))s."
            Write-Host ("`n       injected delay observed: {0:N2}s" -f $stopwatch.Elapsed.TotalSeconds)
        }

        Test-Step 'chaos reset removes injected latency' {
            $reset = Invoke-Api -Method DELETE -Path '/api/ops/catalog/chaos' -Token $script:AdminToken
            Assert-Status $reset @(200) 'Reset catalog chaos'
            Assert-True ($reset.Json.latencyMs -eq 0) 'Chaos latency was not reset to zero.'

            $snapshot = Invoke-Api -Method GET -Path '/api/ops/catalog/chaos' -Token $script:AdminToken
            Assert-Status $snapshot @(200) 'Read catalog chaos snapshot'
            Assert-True ($snapshot.Json.latencyMs -eq 0 -and $null -eq $snapshot.Json.preset) 'Catalog chaos snapshot is not clean.'
        }
    }
}
finally {
    if (-not $SkipChaos) {
        Reset-Chaos
    }
    $script:Client.Dispose()
}

Write-Host ''
Write-Host ('-' * 60)
if ($script:Failures -eq 0) {
    Write-Host "RESULT: PASS ($script:Checks checks)" -ForegroundColor Green
    exit 0
}

Write-Host "RESULT: FAIL ($script:Failures of $script:Checks checks failed)" -ForegroundColor Red
exit 1
