@echo off
setlocal
rem Usage: train.bat <config> <run-id> [extra mlagents-learn options]   e.g. train.bat poca_config match_poca_01
rem Configs: poca_config, ppo_config, sac_config, serve_*_config, return_*_config (see the config folder)
rem Trains, then saves the final model as results\<run-id>\<run-id>.onnx so model names never mix up.
if "%~2"=="" (
  echo Usage: train.bat ^<config^> ^<run-id^> [extra mlagents-learn options]
  exit /b 1
)
set "CFG=%~1"
set "RUN=%~2"
if not exist "config\%CFG%.yaml" (
  echo config\%CFG%.yaml not found
  exit /b 1
)
set "EXTRA="
:next
if "%~3"=="" goto train
set "EXTRA=%EXTRA% %3"
shift /3
goto next
:train
call mlagents-learn "config\%CFG%.yaml" --run-id=%RUN%%EXTRA%
if errorlevel 1 exit /b 1
for %%B in (Agent001 ServeSkill ReturnSkill) do if exist "results\%RUN%\%%B.onnx" copy /Y "results\%RUN%\%%B.onnx" "results\%RUN%\%RUN%.onnx"
