# Hardware validation record

Record Windows version, device model, CPU, GPU, drive, driver availability and exact build. Omit user names, serial numbers and personal paths. Use ordinary workloads.

| Check | Observed result |
| --- | --- |
| Launch, administrator prompt and clean exit | Pending |
| Temperature, power and utilization compared with a reference monitor | Pending |
| Missing readings displayed without fabricated values | Pending |
| Charts, sensor search and alert controls | Pending |

## Forecast evaluation

Record each prediction at time t and match it to the actual reading at t + horizon. Use the same timestamped pairs to compare against predicting the current temperature unchanged. Report mean absolute error in degrees Celsius separately by device, workload and horizon. Count unavailable forecasts separately. Preserve the original prediction when evaluating it later.

| Device | Workload | Horizon | Valid pairs | Unavailable | Model MAE | Unchanged-temperature MAE |
| --- | --- | --- | --- | --- | --- | --- |
| — | — | 5 min | — | — | — | — |
| — | — | 10 min | — | — | — | — |
| — | — | 30 min | — | — | — | — |
