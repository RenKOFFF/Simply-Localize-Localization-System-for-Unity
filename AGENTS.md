# Unity verification on Windows

Launch automated Unity editors and players with `python playgrounds/verification/run_isolated.py <absolute-executable-path> <arguments...>`. The launcher verifies a private Win32 desktop before starting Unity. Pass the usual graphics and test arguments, and use `-logFile` and `-testResults` to collect results. If isolation fails, stop the run and report the error. Keep both physical monitors available to the user.
