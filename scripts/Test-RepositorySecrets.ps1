$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$failures = [Collections.Generic.List[string]]::new()
function Check-Settings($value, [string]$prefix, [string]$file) {
    foreach ($property in $value.PSObject.Properties) {
        $key = $prefix + $property.Name
        if ($property.Value -is [pscustomobject]) { Check-Settings $property.Value ($key + ':') $file }
        elseif ($key -match '^(ConnectionString:|Token$|LoginKey$)|:(Password|Username|Key|SecretKey|AccessKey|DashboardKey)$') {
            $text = [string]$property.Value
            if (![string]::IsNullOrWhiteSpace($text) -and $text -notmatch '^REPLACE_') { $failures.Add("$file contains a value for $key") }
        }
    }
}
Get-ChildItem -LiteralPath $repo -Filter 'appsettings*.json' | ForEach-Object {
    Check-Settings (Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json) '' $_.Name
}
# Check tracked paths, including newly staged paths, without printing secret contents.
$tracked = & git -c "safe.directory=$($repo.Replace('\','/'))" -C $repo ls-files
if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect tracked configuration paths.' }
foreach ($file in $tracked) {
    if ($file -match '^DoConfig/(negosuite-api-secret\.ya?ml|runtime\.env|.*\.local\..*)$|(^|/)\.env(\.|$)' -and
        $file -notmatch '\.example$' -and (Test-Path -LiteralPath (Join-Path $repo $file))) { $failures.Add("Local secret file is tracked: $file") }
}
if ($failures.Count) { throw ($failures -join "`n") }
Write-Output 'Repository configuration check passed (key/path checks only; not a history scan or credential-rotation check).'
