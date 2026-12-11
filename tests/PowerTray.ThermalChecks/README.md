# Dell thermal compatibility checks

Run the deterministic regression checks without changing laptop settings:

```powershell
dotnet run --project tests/PowerTray.ThermalChecks -c Release
```

The checks cover Dell systems that accept only `Performance`, older systems that
accept `UltraPerformance`, preservation of the BIOS password argument, failure
handling, and dashboard readback for both names. Both the tray app and helper
service use the same compatibility runner. The retry is limited to Dell exit 147
(unsupported value) for an `UltraPerformance` request.

For a hardware check, run the same command with `-- --live` as Administrator.
This uses the real CCTK application with the saved PowerTray configuration,
temporarily selects the performance profile, reads it back, then restores and
verifies the original profile. The check does not save PowerTray settings.
