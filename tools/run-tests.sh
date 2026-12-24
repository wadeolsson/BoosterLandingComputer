#!/bin/sh
# Builds and runs the core unit tests.
#
# These cover the parts of the mod that are plain C# -- the slot allocator, signal store,
# trigger evaluator and propellant budget -- and need neither KSP nor a running game. If this
# script fails to build, the usual cause is a Core class having acquired a KSP or Unity type,
# which is exactly the thing it is meant to catch.
set -e

cd "$(dirname "$0")/.."
PROJECT=Source/BoosterLandingComputer.Tests/BoosterLandingComputer.Tests.csproj

msbuild "$PROJECT" /t:Restore /v:quiet
msbuild "$PROJECT" /p:Configuration=Release /v:quiet
exec mono Source/BoosterLandingComputer.Tests/bin/Release/BoosterLandingComputer.Tests.exe
