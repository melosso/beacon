---
title: Deploying on Windows Server
description: "Install Beacon on Windows Server as a Windows service"
---

# Deploying on Windows Server

Use the release archive to run Beacon as a Windows service.

## Installation

### 1. Extract the release

Download `Beacon-<tag>-win-x64.zip` from [Releases](https://github.com/melosso/beacon/releases) and extract it to the folder Beacon runs from.

### 2. Install the ASP.NET Core 11 runtime

Beacon needs the ASP.NET Core 11 runtime:

```powershell
winget install --id Microsoft.DotNet.AspNetCore.11 -e
```

### 3. Generate the keys

Run this in the Beacon folder to create a `.env` file with fresh keys:

```powershell
if (Test-Path .env) { throw ".env already exists" }
function New-Key { $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b) }
$adminKey = New-Key
"SIGNING_KEY=$(New-Key)", "ENCRYPTION_KEY=$(New-Key)", "PEPPER=$(New-Key)", "ADMIN_API_KEY=$adminKey", "PUBLIC_URL=http://localhost:5000" | Set-Content .env
Write-Host "Your API key is: $adminKey"
```

### 4. Start the service

Open PowerShell as Administrator, then install and start the service:

```powershell
.\Beacon.bat install
.\Beacon.bat start
```

### 5. Verify

```powershell
Invoke-RestMethod http://localhost:5000/health
```

Signing in from another machine? Set up [HTTPS](/guide/configuration#https) before you open the admin panel.

Open the admin panel at `http://localhost:5001` and sign in with your `ADMIN_API_KEY`. Next, [set up your first bucket](/guide/buckets).
