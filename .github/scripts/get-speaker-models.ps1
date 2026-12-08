# Downloads the speaker-detection models into the project so they ship inside the app.
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '..\..\src\Tapescript\DiarizationModels'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$base = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'

$seg = Join-Path $dir 'seg.tar.bz2'
Invoke-WebRequest "$base/speaker-segmentation-models/sherpa-onnx-pyannote-segmentation-3-0.tar.bz2" -OutFile $seg
tar -xjf $seg -C $dir
Remove-Item $seg

Invoke-WebRequest "$base/speaker-recongition-models/wespeaker_en_voxceleb_resnet34_LM.onnx" `
  -OutFile (Join-Path $dir 'wespeaker_en_voxceleb_resnet34_LM.onnx')

Get-ChildItem $dir -Recurse -Filter *.onnx | ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName, ($_.Length / 1MB) }
if (-not (Test-Path (Join-Path $dir 'sherpa-onnx-pyannote-segmentation-3-0\model.onnx'))) { throw 'Segmentation model missing' }
