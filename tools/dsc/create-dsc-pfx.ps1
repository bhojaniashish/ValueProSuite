<#
  ValuPro - make the .pfx file a valuer uploads under "My signature" -> "Digital signature certificate (DSC)".

  Option 1: export a DSC that is already installed on this PC (Windows certificate store) to a .pfx.
  Option 2: make a TEST certificate, to try digital signing in ValuPro. A self-made certificate is not
            issued by a licensed certifying authority, so it is NOT a legally valid DSC for bank reports.

  Run it with create-dsc-pfx.bat (double-click). For scripted use:
    create-dsc-pfx.ps1 -Mode Test -Name "Sneha Kulkarni" -Password "..." [-OutFile x.pfx] [-Years 2]
#>
param(
    [ValidateSet('', 'Export', 'Test')] [string] $Mode = '',
    [string] $Name,
    [string] $Organisation,
    [string] $Email,
    [int] $Years = 2,
    [string] $Password,
    [string] $Thumbprint,
    [string] $OutFile
)

$ErrorActionPreference = 'Stop'

# Document signing usages: Microsoft "Document Signing" and Adobe "Authentic Documents Trust".
$DocSigningEku = '1.3.6.1.4.1.311.10.3.12', '1.2.840.113583.1.1.5'

function Write-Title($text) { Write-Host ''; Write-Host $text -ForegroundColor Cyan; Write-Host ('-' * $text.Length) -ForegroundColor Cyan }
function Write-Ok($text) { Write-Host $text -ForegroundColor Green }
function Write-Warn($text) { Write-Host $text -ForegroundColor Yellow }

function Get-CN($dn) {
    if ($dn -match '(?:^|,\s*)CN=("?)([^,"]+)\1') { return $Matches[2].Trim() }
    return $dn
}

function Get-SafeFileName($text) {
    $safe = ($text -replace '[^A-Za-z0-9 _-]', '').Trim() -replace '\s+', '-'
    if (-not $safe) { $safe = 'certificate' }
    return $safe
}

function Get-DefaultOutFile($cn) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    if (-not $desktop -or -not (Test-Path $desktop)) { $desktop = (Get-Location).Path }
    return Join-Path $desktop ("DSC-{0}-{1}.pfx" -f (Get-SafeFileName $cn), (Get-Date -Format 'yyyyMMdd'))
}

function Read-NewPassword {
    if ($Password) { return (ConvertTo-SecureString $Password -AsPlainText -Force) }
    while ($true) {
        Write-Host ''
        Write-Host 'Choose a password for the .pfx file. You type it again in ValuPro when you upload the file.'
        $p1 = Read-Host 'Password (at least 8 characters)' -AsSecureString
        $p2 = Read-Host 'Type it again' -AsSecureString
        $t1 = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($p1))
        $t2 = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($p2))
        if ($t1.Length -lt 8) { Write-Warn 'Too short. Use at least 8 characters.'; continue }
        if ($t1 -ne $t2) { Write-Warn 'The two passwords are different. Try again.'; continue }
        return $p1
    }
}

function Export-Pfx($cert, $secure, $path) {
    $dir = Split-Path -Parent $path
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
    try {
        # AES-256 protection where Windows supports it (Windows 10 1709 and later).
        Export-PfxCertificate -Cert $cert -FilePath $path -Password $secure -ChainOption BuildChain -CryptoAlgorithmOption AES256_SHA256 | Out-Null
    }
    catch [System.Management.Automation.ParameterBindingException] {
        Export-PfxCertificate -Cert $cert -FilePath $path -Password $secure -ChainOption BuildChain | Out-Null
    }
}

function Show-Done($path, $cert, [bool] $test) {
    Write-Host ''
    Write-Ok "Saved: $path"
    Write-Host ("Issued to : {0}" -f (Get-CN $cert.Subject))
    Write-Host ("Issued by : {0}" -f (Get-CN $cert.Issuer))
    Write-Host ("Valid till: {0:dd MMM yyyy}" -f $cert.NotAfter)
    Write-Host ''
    Write-Host 'Next: in ValuPro open your name (top right) -> My signature -> Digital signature certificate (DSC),'
    Write-Host 'choose this file and type the password.'
    if ($test) {
        Write-Host ''
        Write-Warn 'This is a TEST certificate made on this PC. PDF readers show the signature as "validity unknown",'
        Write-Warn 'and it is not a legally valid DSC. For real reports use a DSC from a licensed certifying authority.'
    }
    Write-Warn 'Keep the .pfx file and its password private: anyone with both can sign as you. Delete the file after uploading.'
}

# ------------------------------------------------------------------ option 1: export an installed DSC

function Invoke-Export {
    Write-Title 'Export a DSC installed on this PC'
    $now = Get-Date
    $certs = @(Get-ChildItem Cert:\CurrentUser\My | Where-Object {
        $_.HasPrivateKey -and $_.NotAfter -gt $now -and $_.NotBefore -le $now -and (
            -not ($_.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension] }) -or
            ($_.Extensions | Where-Object { $_ -is [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension] } |
                Where-Object { $_.KeyUsages -band ([System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature -bor [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::NonRepudiation) }))
    } | Sort-Object NotAfter -Descending)

    if ($certs.Count -eq 0) {
        Write-Warn 'No usable signing certificate with a private key was found in your Windows certificate store.'
        Write-Host 'If your DSC is on a USB token, plug it in and install the token driver from your certifying authority.'
        Write-Host 'Most Class 3 DSCs on tokens cannot be exported at all; ask your certifying authority for a'
        Write-Host 'document-signing certificate issued as a .pfx file instead.'
        return
    }

    $cert = $null
    if ($Thumbprint) {
        $cert = $certs | Where-Object { $_.Thumbprint -eq $Thumbprint } | Select-Object -First 1
        if (-not $cert) { throw "No usable certificate with thumbprint $Thumbprint." }
    }
    else {
        Write-Host ''
        for ($i = 0; $i -lt $certs.Count; $i++) {
            $c = $certs[$i]
            Write-Host ("  [{0}] {1}  (by {2}, valid till {3:dd MMM yyyy})" -f ($i + 1), (Get-CN $c.Subject), (Get-CN $c.Issuer), $c.NotAfter)
        }
        Write-Host ''
        while (-not $cert) {
            $pick = Read-Host ("Which certificate? 1-{0}" -f $certs.Count)
            $n = 0
            if ([int]::TryParse($pick, [ref] $n) -and $n -ge 1 -and $n -le $certs.Count) { $cert = $certs[$n - 1] }
            else { Write-Warn 'Type one of the numbers shown.' }
        }
    }

    $secure = Read-NewPassword
    $path = if ($OutFile) { $OutFile } else { Get-DefaultOutFile (Get-CN $cert.Subject) }
    try {
        Export-Pfx $cert $secure $path
    }
    catch {
        Write-Host ''
        Write-Warn 'Windows would not export this certificate with its private key.'
        Write-Host 'That usually means the key is on a USB token or was installed as "not exportable".'
        Write-Host 'Ask your certifying authority for a document-signing certificate issued as a .pfx file.'
        Write-Host ("Details: {0}" -f $_.Exception.Message)
        return
    }
    Show-Done $path $cert $false
}

# ------------------------------------------------------------------ option 2: test certificate

function Invoke-Test {
    Write-Title 'Make a TEST certificate (for trying ValuPro only)'
    Write-Warn 'A self-made certificate is not a legally valid DSC. Use it to test digital signing, not for real bank reports.'

    $cn = $Name
    while (-not $cn -or -not $cn.Trim()) { $cn = Read-Host 'Full name exactly as in ValuPro (e.g. Sneha Kulkarni)' }
    $cn = ($cn -replace '[,=+<>#;"\\]', ' ').Trim()

    $org = $Organisation
    if ($null -eq $org -and -not $Password) { $org = Read-Host 'Firm name (optional, press Enter to skip)' }
    $org = if ($org) { ($org -replace '[,=+<>#;"\\]', ' ').Trim() } else { '' }

    $mail = $Email
    if ($null -eq $mail -and -not $Password) { $mail = Read-Host 'Email (optional, press Enter to skip)' }

    $subject = "CN=$cn"
    if ($org) { $subject += ", O=$org" }
    if ($mail) { $subject += ", E=$($mail.Trim())" }
    $subject += ', C=IN'

    $secure = Read-NewPassword
    $path = if ($OutFile) { $OutFile } else { Get-DefaultOutFile $cn }

    $cert = New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName "ValuPro test DSC - $cn" `
        -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
        -KeyUsage DigitalSignature, NonRepudiation `
        -TextExtension @("2.5.29.37={text}$($DocSigningEku -join ',')") `
        -NotBefore (Get-Date).AddMinutes(-5) -NotAfter (Get-Date).AddYears([Math]::Max(1, [Math]::Min($Years, 5))) `
        -CertStoreLocation Cert:\CurrentUser\My
    try {
        Export-Pfx $cert $secure $path
        Show-Done $path $cert $true
    }
    finally {
        # The .pfx is the only copy we keep; don't leave the test key in the Windows store.
        Remove-Item -Path ("Cert:\CurrentUser\My\{0}" -f $cert.Thumbprint) -DeleteKey -ErrorAction SilentlyContinue
    }
}

# ------------------------------------------------------------------ menu

if (-not $Mode) {
    Write-Title 'ValuPro - DSC certificate file (.pfx) for "My signature"'
    Write-Host '  [1] Export my DSC that is installed on this PC   (for real reports)'
    Write-Host '  [2] Make a TEST certificate                      (to try ValuPro; not legally valid)'
    Write-Host ''
    while (-not $Mode) {
        switch (Read-Host 'Choose 1 or 2') { '1' { $Mode = 'Export' } '2' { $Mode = 'Test' } default { Write-Warn 'Type 1 or 2.' } }
    }
}

try {
    if ($Mode -eq 'Export') { Invoke-Export } else { Invoke-Test }
}
catch {
    Write-Host ''
    Write-Host ("Something went wrong: {0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 1
}
