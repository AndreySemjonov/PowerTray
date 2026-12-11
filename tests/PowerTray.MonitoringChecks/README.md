# Background monitoring checks

Run `dotnet run --project tests/PowerTray.MonitoringChecks -c Release`.

Checks the real view model's timer across hidden, visible, diagnostic, enabled,
disabled, stop, and restart states; saved settings; the paused refresh guard; and
release of sensor/counter resources. Settings use a temporary fixture directory.
Scheduled hardware reads are held in progress so these checks do not collect
telemetry, change power profiles, or modify the user's history/settings.
