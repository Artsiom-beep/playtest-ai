# Train an ML-Agents behavior against the standalone training player, then install the model.
#
#   ./python/training/train.ps1 -Behavior Explorer -RunId explorer_v1
#   ./python/training/train.ps1 -Behavior Npc -RunId npc_v1
#
# Prerequisites (once):
#   cd python/training; uv sync
#   Unity.exe -batchmode -quit -projectPath unity -executeMethod PlaytestAI.Editor.PlayerBuilder.BuildTrainingPlayer
# Then rebuild the arena (ArenaBuilder.Build) so the prefabs pick up the new model.
param(
    [Parameter(Mandatory)][ValidateSet("Explorer", "Npc")][string]$Behavior,
    [Parameter(Mandatory)][ValidatePattern("^[A-Za-z0-9_.-]{1,64}$")][string]$RunId,
    [int]$NumEnvs = 4,
    [int]$BasePort = 5005,  # use a different port (e.g. 5105) to train two behaviors at once
    [string]$Player = "unity/Builds/Training/PlaytestAI.exe",  # relative to the repo root
    [switch]$Resume
)
$ErrorActionPreference = "Stop"
$repo = Resolve-Path (Join-Path $PSScriptRoot "../..")
$config = @{ Explorer = "explorer_ppo_curiosity.yaml"; Npc = "npc_bc_gail.yaml" }[$Behavior]
$request = Join-Path $PSScriptRoot "requests/$($Behavior.ToLower()).json"
$player = Join-Path $repo $Player
if (-not (Test-Path $player)) { throw "Training player not found: $player (build it first, see header)" }

Push-Location $repo
try {
    $mode = if ($Resume) { "--resume" } else { "--force" }
    # --env-args must be last: everything after it is passed to the player.
    & (Join-Path $PSScriptRoot ".venv/Scripts/mlagents-learn.exe") `
        (Join-Path $PSScriptRoot "configs/$config") `
        --run-id $RunId --env $player --num-envs $NumEnvs --base-port $BasePort --no-graphics $mode `
        --env-args -playtestRequest $request
    if ($LASTEXITCODE -ne 0) { throw "mlagents-learn failed ($LASTEXITCODE)" }

    $onnx = Join-Path $repo "results/$RunId/$Behavior.onnx"
    $models = Join-Path $repo "unity/Assets/PlaytestAI/Models"
    New-Item -ItemType Directory -Force $models | Out-Null
    Copy-Item $onnx (Join-Path $models "$Behavior.onnx") -Force
    Write-Host "Installed $onnx -> unity/Assets/PlaytestAI/Models/$Behavior.onnx"
}
finally { Pop-Location }
