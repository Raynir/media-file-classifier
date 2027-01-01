<#
.SYNOPSIS
    Lists the DLLs that each native library of a published build imports, and which of them the build itself doesn't carry (MFC-859).

.DESCRIPTION
    A clean Windows machine has the Windows system DLLs but not necessarily the Visual C++ runtime (vcruntime140.dll,
    msvcp140.dll, ...). This reads the import table of every native .dll under the publish folder and prints, per
    import that isn't in the folder, whether it is a Windows API set or system DLL ("system") or something the user
    would have to install ("MISSING"). Works on any machine: it parses the files and loads nothing. Delay-loaded imports are not covered.

.PARAMETER PublishDir
    The published app folder (the unzipped release).

.EXAMPLE
    pwsh tools/clean-machine/Get-NativeImports.ps1 artifacts/release/1.6.0/publish
#>
#requires -Version 7
[CmdletBinding()]
param([Parameter(Mandatory)][string] $PublishDir)

$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text;

public static class PeImports
{
    public static string[] Read(string path)
    {
        var result = new List<string>();
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (pe.PEHeaders.PEHeader == null) return Array.Empty<string>();
        var directory = pe.PEHeaders.PEHeader.ImportTableDirectory;
        if (pe.PEHeaders.PEHeader == null || directory.Size == 0) return Array.Empty<string>();
        var sections = pe.PEHeaders.SectionHeaders;
        int ToOffset(int rva)
        {
            foreach (var s in sections)
                if (rva >= s.VirtualAddress && rva < s.VirtualAddress + Math.Max(s.VirtualSize, s.SizeOfRawData))
                    return rva - s.VirtualAddress + s.PointerToRawData;
            return -1;
        }
        var data = File.ReadAllBytes(path);
        var offset = ToOffset(directory.RelativeVirtualAddress);
        while (offset > 0 && offset + 20 <= data.Length)
        {
            var nameRva = BitConverter.ToInt32(data, offset + 12);
            if (nameRva == 0) break;
            var nameOffset = ToOffset(nameRva);
            var end = nameOffset;
            while (data[end] != 0) end++;
            result.Add(Encoding.ASCII.GetString(data, nameOffset, end - nameOffset));
            offset += 20;
        }
        return result.ToArray();
    }
}
'@

$root = (Resolve-Path $PublishDir).Path
$carried = @{}
Get-ChildItem $root -Recurse -File -Filter *.dll | ForEach-Object { $carried[$_.Name.ToLowerInvariant()] = $true }
$system = Join-Path $env:WINDIR 'System32'

$rows = foreach ($dll in Get-ChildItem $root -Recurse -File -Filter *.dll) {
    try { $imports = [PeImports]::Read($dll.FullName) }
    catch {
        [pscustomobject]@{ Library = [IO.Path]::GetRelativePath($root, $dll.FullName); Import = "(unreadable: $($_.Exception.Message))"; Kind = 'unreadable' }
        continue
    }
    foreach ($import in $imports) {
        $name = $import.ToLowerInvariant()
        if ($carried.ContainsKey($name)) { continue }
        $kind = if ($name -like 'api-ms-win-*' -or $name -like 'ext-ms-win-*') { 'system' }
                elseif ($name -match '^(vcruntime|msvcp|concrt|vcomp|vccorlib)\d' -or $name -match '^(msvcr|msvcp)\d+\.dll$') { 'MISSING' }
                elseif (Test-Path (Join-Path $system $name)) { 'system' }
                else { 'unknown' }
        [pscustomobject]@{ Library = [IO.Path]::GetRelativePath($root, $dll.FullName); Import = $import; Kind = $kind; OnThisMachine = [bool](Test-Path (Join-Path $system $import)) }
    }
}
$rows = @($rows)
$rows | Where-Object Kind -ne 'system' | Sort-Object Kind, Import, Library | Format-Table -AutoSize
$summary = $rows | Where-Object Kind -ne 'system' | Group-Object Import | ForEach-Object { '{0}: {1} librar{2}' -f $_.Name, $_.Count, $(if ($_.Count -eq 1) { 'y' } else { 'ies' }) }
if ($summary) { Write-Host "Imports the build doesn't carry (not Windows system DLLs):`n  $($summary -join "`n  ")" } else { Write-Host 'Every import is in the build or is a Windows system DLL.' }

# Rows the caller can use: returned as output objects only when dot-sourced is not needed; exit status for scripts.
# The Visual C++ runtime is a known prerequisite of ONNX Runtime and the Whisper libraries: Setup installs it (MFC-863).
$needsRuntime = '^(onnxruntime(_providers_shared)?|runtimes[\\/][^\\/]+[\\/](ggml(-\w+)?-)?whisper)\.dll$'
if ($rows | Where-Object { $_.Kind -in 'unknown', 'unreadable' -or ($_.Kind -eq 'MISSING' -and $_.Library -notmatch $needsRuntime) }) { exit 2 }
