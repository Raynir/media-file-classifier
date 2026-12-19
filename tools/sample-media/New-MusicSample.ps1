<#
.SYNOPSIS
Generates the music-only sample video in tests/SampleMedia (E06-S09-T03): instrumental music with no voice.

.DESCRIPTION
The music is synthesized here, so it has no license: a 12-second loop of four chords (C, A minor, F, G) struck like a
piano on every beat, a bass line, a plucked melody, a kick drum on the beats and a noise hi-hat between them, at
120 beats per minute. The video is a small test pattern. The noise uses a fixed seed, so every run writes the same
audio. The output is committed, so CI doesn't need this script.

Requirements: ffmpeg on PATH.

.EXAMPLE
pwsh tools/sample-media/New-MusicSample.ps1 tests/SampleMedia
#>
param(
    [Parameter(Mandatory)]
    [string] $Output
)

$ErrorActionPreference = 'Stop'

$rate = 16000
$seconds = 12
$beat = 0.5
$count = $rate * $seconds

# MIDI note numbers: chords (root, third, fifth), bass (root an octave down) and the melody (two notes per beat).
$chords = @(@(60, 64, 67), @(57, 60, 64), @(53, 57, 60), @(55, 59, 62))
$melody = @(72, 76, 79, 76, 72, 74, 76, 79, 69, 72, 76, 72, 69, 71, 72, 76,
            65, 69, 72, 69, 65, 67, 69, 72, 67, 71, 74, 71, 67, 69, 71, 74)

function Get-Frequency([int] $note) { 440.0 * [Math]::Pow(2.0, ($note - 69) / 12.0) }

# A note with three harmonics and an exponential decay, like a struck string.
function Get-Pluck([double] $frequency, [double] $t, [double] $decay) {
    $envelope = [Math]::Exp(-$t * $decay) * [Math]::Min(1.0, $t * 200.0)
    $phase = 2.0 * [Math]::PI * $frequency * $t
    $envelope * ([Math]::Sin($phase) + 0.5 * [Math]::Sin(2.0 * $phase) + 0.25 * [Math]::Sin(3.0 * $phase))
}

$random = [Random]::new(1707)
$samples = [double[]]::new($count)
for ($i = 0; $i -lt $count; $i++) {
    $time = $i / $rate
    $beatIndex = [int][Math]::Floor($time / $beat)
    $inBeat = $time - $beatIndex * $beat
    $chord = $chords[[int][Math]::Floor($time / 3.0) % 4]

    $value = 0.0
    foreach ($note in $chord) { $value += 0.12 * (Get-Pluck (Get-Frequency $note) $inBeat 4.0) }
    $value += 0.25 * (Get-Pluck (Get-Frequency ($chord[0] - 24)) $inBeat 3.0)

    $half = $beat / 2.0
    $melodyIndex = [int][Math]::Floor($time / $half)
    $value += 0.2 * (Get-Pluck (Get-Frequency $melody[$melodyIndex % $melody.Count]) ($time - $melodyIndex * $half) 6.0)

    # Kick: a sine falling from 120 Hz to 50 Hz on each beat. Hi-hat: a short noise burst on each off-beat.
    $kickFrequency = 50.0 + 70.0 * [Math]::Exp(-$inBeat * 30.0)
    $value += 0.5 * [Math]::Exp(-$inBeat * 18.0) * [Math]::Sin(2.0 * [Math]::PI * $kickFrequency * $inBeat)
    $offBeat = $inBeat - $half
    if ($offBeat -ge 0) { $value += 0.15 * [Math]::Exp(-$offBeat * 60.0) * ($random.NextDouble() * 2.0 - 1.0) }

    $samples[$i] = $value
}

$peak = ($samples | ForEach-Object { [Math]::Abs($_) } | Measure-Object -Maximum).Maximum
$pcm = [byte[]]::new($count * 2)
for ($i = 0; $i -lt $count; $i++) {
    $sample = [int16][Math]::Round($samples[$i] / $peak * 0.8 * 32767)
    [BitConverter]::GetBytes($sample).CopyTo($pcm, $i * 2)
}

New-Item -ItemType Directory -Force $Output | Out-Null
$work = Join-Path ([IO.Path]::GetTempPath()) "mfc-music-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    $raw = Join-Path $work 'music.pcm'
    [IO.File]::WriteAllBytes($raw, $pcm)

    # 160x120 test pattern at 5 fps; mono AAC at 32 kbit/s; no metadata.
    & ffmpeg -nostdin -v error -y `
        -f lavfi -i 'testsrc=size=160x120:rate=5' `
        -f s16le -ar $rate -ac 1 -i $raw `
        -map 0:v -map 1:a -t $seconds `
        -c:v libx264 -preset veryslow -crf 40 -pix_fmt yuv420p `
        -c:a aac -b:a 32k -ac 1 `
        -map_metadata -1 -fflags +bitexact -flags:v +bitexact -flags:a +bitexact `
        (Join-Path $Output 'video-music.mp4')
    if ($LASTEXITCODE -ne 0) { throw 'ffmpeg failed for video-music.mp4' }
}
finally {
    Remove-Item -Recurse -Force $work
}
