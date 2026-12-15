.DEFAULT_GOAL := help

DOTNET ?= dotnet
CONFIG ?= Debug
PROJECT ?=
FILTER ?=
ARGS ?=

PAL_CLI_PROJ := tools/Pal.Cli/Pal.Cli.csproj
LINT_TARGETS := $(CURDIR)/tools/Pal.Cli/Lint.targets
UNIT_SETTINGS := tests/unit.runsettings

ifneq ($(strip $(FILTER)),)
FILTER_ARG := --filter "$(FILTER)"
else
FILTER_ARG :=
endif

UNIT_PROJ_core := tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj
UNIT_PROJ_analyzers := tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj
UNIT_PROJ_extract := tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj
UNIT_PROJ_solver := tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj
UNIT_PROJ_cli := tests/Pal.Cli.Tests/Pal.Cli.Tests.csproj

INT_PROJ_extract := tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj
INT_PROJ_solver := tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj
INT_PROJ_cli := tests/Pal.Cli.Tests/Pal.Cli.Tests.csproj

.PHONY: help lint unit integration lint-guard

help:
	$(info godot-pal cross-platform Makefile)
	$(info )
	$(info Targets:)
	$(info   make help         Show this task directory)
	$(info   make lint         Rebuild Pal.Game + Pal.Game.Tests with mandatory analyzers (no engine))
	$(info   make unit         Run pure-.NET unit tests (PROJECT=core|analyzers|extract|solver|cli))
	$(info   make integration  Run pure-.NET integration tests (PROJECT=extract|solver|cli))
	$(info   make lint-guard   Run Pal.Cli resource-lint guard and self-tests)
	$(info )
	$(info Variables:)
	$(info   CONFIG=Debug|Release   Build/test configuration (default: Debug))
	$(info   PROJECT=<name>         Scope unit or integration to a single test project)
	$(info   FILTER=<expr>          Pass --filter "<expr>" to dotnet test)
	$(info   ARGS=<extra args>      Pass additional CLI arguments through)

lint:
	$(DOTNET) build tests/Pal.Game.Tests/Pal.Game.Tests.csproj --configuration $(CONFIG) --nologo -v minimal -t:Rebuild -p:BuildProjectReferences=true -p:RunAnalyzers=true -p:RunAnalyzersDuringBuild=true -p:EnableNETAnalyzers=true -p:NoWarn=NU1605 -p:WarningsAsErrors=PAL0007 "-p:CustomAfterMicrosoftCommonTargets=$(LINT_TARGETS)" $(ARGS)

lint-guard:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- test lint-guard $(ARGS)

ifeq ($(strip $(PROJECT)),)
unit:
	$(DOTNET) test $(UNIT_PROJ_core) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_analyzers) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_extract) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_solver) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_cli) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
else
UNIT_SELECTED := $(UNIT_PROJ_$(PROJECT))
ifeq ($(strip $(UNIT_SELECTED)),)
unit:
	$(error Unknown unit PROJECT='$(PROJECT)'. Expected: core, analyzers, extract, solver, cli)
else
unit:
	$(DOTNET) test $(UNIT_SELECTED) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
endif
endif

ifeq ($(strip $(PROJECT)),)
integration:
	$(DOTNET) test $(INT_PROJ_extract) --configuration $(CONFIG) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(INT_PROJ_solver) --configuration $(CONFIG) --nologo -v minimal $(FILTER_ARG) $(ARGS)
else
INT_SELECTED := $(INT_PROJ_$(PROJECT))
ifeq ($(strip $(INT_SELECTED)),)
integration:
	$(error Unknown integration PROJECT='$(PROJECT)'. Expected: extract, solver, cli)
else
integration:
	$(DOTNET) test $(INT_SELECTED) --configuration $(CONFIG) --nologo -v minimal $(FILTER_ARG) $(ARGS)
endif
endif
