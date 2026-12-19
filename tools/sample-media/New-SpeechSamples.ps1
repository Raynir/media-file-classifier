<#
.SYNOPSIS
Generates the speech sample videos in tests/SampleMedia (E06-S09-T01, T02): one English, one Russian.

.DESCRIPTION
Each video is a small test pattern with a synthetic voice from the Windows text-to-speech voices (System.Speech):
"Microsoft Zira Desktop" for English and "Microsoft Irina Desktop" for Russian. The speech starts after one second of
silence, so transcript timestamps can be checked. The output is committed, so CI doesn't need this script.

Requirements: Windows with both voices installed, and ffmpeg on PATH.

.EXAMPLE
pwsh tools/sample-media/New-SpeechSamples.ps1 tests/SampleMedia
#>
param(
    [Parameter(Mandatory)]
    [string] $Output
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech

$samples = @(
    @{ File = 'video-speech-en.mp4'; Voice = 'Microsoft Zira Desktop'; Text = 'The quick brown fox jumps over the lazy dog. Then it runs to the river.' },
    @{ File = 'video-speech-ru.mp4'; Voice = 'Microsoft Irina Desktop'; Text = 'Мама мыла раму. Кошка спала на тёплом подоконнике.' }
)

New-Item -ItemType Directory -Force $Output | Out-Null
$work = Join-Path ([IO.Path]::GetTempPath()) "mfc-speech-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    foreach ($sample in $samples) {
        $wav = Join-Path $work ($sample.File + '.wav')
        $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
        try {
            $synth.SelectVoice($sample.Voice)
            $synth.SetOutputToWaveFile($wav)
            $synth.Speak($sample.Text)
        }
        finally {
            $synth.Dispose()
        }

        # One second of silence first; 160x120 test pattern at 5 fps; mono AAC at 32 kbit/s; no metadata.
        & ffmpeg -nostdin -v error -y `
            -f lavfi -i 'testsrc=size=160x120:rate=5' `
            -i $wav `
            -filter_complex '[1:a]adelay=1000,aresample=16000[a]' `
            -map 0:v -map '[a]' -shortest `
            -c:v libx264 -preset veryslow -crf 40 -pix_fmt yuv420p `
            -c:a aac -b:a 32k -ac 1 `
            -map_metadata -1 -fflags +bitexact -flags:v +bitexact -flags:a +bitexact `
            (Join-Path $Output $sample.File)
        if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed for $($sample.File)" }
    }
}
finally {
    Remove-Item -Recurse -Force $work
}
