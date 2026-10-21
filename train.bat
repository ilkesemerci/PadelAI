@echo off
rem Usage: train.bat <run-id> [extra mlagents-learn options]   e.g. train.bat padel_hit_03
rem Trains, then saves the final model as results\<run-id>\<run-id>.onnx so model names never mix up.
mlagents-learn config/padel_ppo.yaml --run-id=%*
copy /Y results\%1\Agent001.onnx results\%1\%1.onnx
