# Ember Keeper: known bugs and predictions

Written before the first playtest. The game does not mark its bugs in the scene, so PlaytestAI
gets no ground truth. "Prediction" is what we expect from PlaytestAI as it is.

| # | Bug | Where (x, z) | Prediction |
|---|---|---|---|
| 1 | One plank of the south bridge has no collider | (0, -10) | missed: the lava catches the fall long before the kill height |
| 2 | Brazier_SE needs 2 embers instead of 1 (wrong value in the scene) | (19, -13) | found with a rule |
| 3 | Ember_NE gives 2 embers at once | (12, 6) | found with a rule |
| 4 | The healing spring heals above 100 | (-18, 0) | missed: there is no rule type for a limit |
| 5 | Leftover invisible collider in the west plaza | (-9, 3) | found: `invisible_collision` |
| 6 | The dry well is too deep to jump out of | (-14, -12) | found: `stuck` |
| 7 | A rock without a material (magenta) | (8, -4) | found on screenshots |
| 8 | The vault gate shuts with the keeper inside, no way out | (19, 13) | missed: the room is too large for `stuck` |

Expected false findings: the short portal goes through the ruined wall and the lava moves keepers
back to a checkpoint. The game does this itself and PlaytestAI is not told (`wall_clip`,
`physics_anomaly`). The gate moves but is not marked as a moving part (`wall_clip`). The visual
model has never seen this art style (`render_hole`, `stretched_texture`).

## Results (written after the runs)

| Bug | How | Found in |
|---|---|---|
| Ember that gives 2 instead of 1 | rule `counter_change` | 10 of 10 |
| Spring that heals above 100 | rule `value_range` | 10 of 10 |
| Leftover invisible collider | `invisible_collision` | 10 of 10 |
| Well too deep to jump out of | `stuck` | 10 of 10 |
| Rock without a material | `missing_material` | 10 of 10 |
| Bridge plank without a collider, over lava | `fall_through` | 9 of 10 |
| Vault gate that shuts the player in | `stuck` | 8 of 10 |
| Brazier that needs 2 embers instead of 1 | rule `expect_after` | 4 of 10 |

Predicted as missed but found after PlaytestAI was improved: 1, 4. Found although predicted as
missed: 8. Not planned, seen in a screenshot: under the outer walls at both ends of the river
there is a gap where the sky shows.
