param(
    [Parameter(Mandatory = $true)][string]$TsvPath,
    [Parameter(Mandatory = $true)][string]$ScanRoot,
    [Parameter(Mandatory = $true)][string]$OutFile
)

$used = New-Object System.Collections.Generic.HashSet[string]
if (Test-Path $ScanRoot) {
    $files = Get-ChildItem -Path $ScanRoot -Recurse -Include "*.xaml", "*.cs" -File | Where-Object {
        $_.FullName -notmatch '\\(obj|bin)\\'
    }
    $rxXaml = [regex]'Symbol="([A-Za-z0-9_]+)"'
    $rxCs = [regex]'MaterialSymbol\.([A-Za-z0-9_]+)'
    foreach ($f in $files) {
        $text = [System.IO.File]::ReadAllText($f.FullName)
        foreach ($m in $rxXaml.Matches($text)) { [void]$used.Add($m.Groups[1].Value) }
        foreach ($m in $rxCs.Matches($text)) { [void]$used.Add($m.Groups[1].Value) }
    }
}

$trimAll = ($used.Count -eq 0)
$lines = [System.IO.File]::ReadAllLines($TsvPath, [System.Text.UTF8Encoding]::new($false))
$totalCount = 0
$keptCount = 0

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("// Auto-generated at compile time by TrimIcons.ps1 (unused icons stripped).")
[void]$sb.AppendLine("namespace MaterialSymbols")
[void]$sb.AppendLine("{")
[void]$sb.AppendLine("    internal static class MaterialSymbolData")
[void]$sb.AppendLine("    {")
[void]$sb.AppendLine("        public static string GetPath(MaterialSymbol symbol, bool filled)")
[void]$sb.AppendLine("        {")
[void]$sb.AppendLine("            switch (symbol)")
[void]$sb.AppendLine("            {")

foreach ($line in $lines) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $parts = $line -split "`t"
    if ($parts.Length -lt 3) { continue }
    $totalCount++

    $snake = $parts[0]
    $seg = $snake -split '_'
    $pascal = ($seg | ForEach-Object { if ($_.Length -gt 0) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) } }) -join ''
    if ($pascal -match '^[0-9]') { $pascal = '_' + $pascal }

    if ($trimAll -or $used.Contains($pascal)) {
        $keptCount++
        $p0 = $parts[1]
        $p1 = $parts[2]
        [void]$sb.AppendLine("                case MaterialSymbol.${pascal}:")
        if ($p0 -eq $p1) {
            [void]$sb.AppendLine("                    return `"$p0`";")
        } else {
            [void]$sb.AppendLine("                    return filled ? `"$p1`" : `"$p0`";")
        }
    }
}

[void]$sb.AppendLine("                default:")
[void]$sb.AppendLine("                    return null;")
[void]$sb.AppendLine("            }")
[void]$sb.AppendLine("        }")
[void]$sb.AppendLine("    }")
[void]$sb.AppendLine("}")

$newContent = $sb.ToString()
$outDir = [System.IO.Path]::GetDirectoryName($OutFile)
if (-not [string]::IsNullOrEmpty($outDir) -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

$existing = if (Test-Path $OutFile) { [System.IO.File]::ReadAllText($OutFile, [System.Text.UTF8Encoding]::new($false)) } else { $null }
if ($existing -ne $newContent) {
    [System.IO.File]::WriteAllText($OutFile, $newContent, [System.Text.UTF8Encoding]::new($false))
}

Write-Output "[MaterialSymbols] Trimmed $totalCount -> $keptCount used icons."
