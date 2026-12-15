.DEFAULT_GOAL := help

DOTNET ?= dotnet
CONFIG ?= Debug
PROJECT ?=
FILTER ?=
BASE ?=
GODOT_PATH ?=
PLATFORM ?= auto
DESTINATION ?=
ORACLE_ACTION ?= status
ARGS ?=

PAL_CLI_PROJ := tools/Pal.Cli/Pal.Cli.csproj
LINT_TARGETS := $(CURDIR)/tools/Pal.Cli/Lint.targets
UNIT_SETTINGS := tests/unit.runsettings

ifneq ($(strip $(FILTER)),)
FILTER_ARG := --filter "$(FILTER)"
else
FILTER_ARG :=
endif

ifneq ($(strip $(BASE)),)
BASE_ARG := --base "$(BASE)"
else
BASE_ARG :=
endif

ifneq ($(strip $(GODOT_PATH)),)
GODOT_PATH_ARG := --godot-path "$(GODOT_PATH)"
else
GODOT_PATH_ARG :=
endif

ifneq ($(strip $(DESTINATION)),)
DESTINATION_ARG := --destination "$(DESTINATION)"
else
DESTINATION_ARG :=
endif

UNIT_PROJ_core := tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj
UNIT_PROJ_analyzers := tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj
UNIT_PROJ_extract := tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj
UNIT_PROJ_solver := tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj
UNIT_PROJ_cli := tests/Pal.Cli.Tests/Pal.Cli.Tests.csproj

INT_PROJ_extract := tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj
INT_PROJ_solver := tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj
INT_PROJ_cli := tests/Pal.Cli.Tests/Pal.Cli.Tests.csproj

.PHONY: help lint unit integration lint-guard affected check-map check-arch check-ledger godot-install godot-install-templates godot-locate godot-import inspect solve-battle oracle sync-skills

help:
	$(info godot-pal cross-platform Makefile)
	$(info )
	$(info Targets:)
	$(info   make help                     Show this task directory)
	$(info   make lint                     Rebuild Pal.Game + Pal.Game.Tests with mandatory analyzers (no engine))
	$(info   make unit                     Run pure-.NET unit tests (PROJECT=core|analyzers|extract|solver|cli))
	$(info   make integration              Run pure-.NET integration tests (PROJECT=extract|solver|cli))
	$(info   make affected                 Select and run affected tests from git diff (BASE=<ref>, ARGS=--explain))
	$(info   make check-map                Verify MSBuild dependency graph and tests/affected-map.json)
	$(info   make check-arch               Run unit boundary, repo hygiene, map self-check, ledger, and analyzer build)
	$(info   make check-ledger             Verify capability & asset ledgers have zero drift (ARGS=--update))
	$(info   make lint-guard               Run Pal.Cli resource-lint guard and self-tests)
	$(info   make godot-install            Download and verify pinned Godot 4.7.2-stable mono)
	$(info   make godot-install-templates  Download and install pinned Godot 4.7.2-stable mono export templates)
	$(info   make godot-locate             Resolve and verify pinned Godot executable version)
	$(info   make godot-import             Warm Godot --headless --editor --import cache for Pal.Game & Pal.Game.Tests)
	$(info   make inspect                  Pure-.NET read-only world/script/map/corpus query (no Godot lock))
	$(info   make solve-battle             Validate arguments and run offline battle solver CLI)
	$(info   make oracle                   Run out-of-repo Reference Oracle comparison/sync/review (ORACLE_ACTION=...))
	$(info   make sync-skills              Idempotently bridge .claude/skills -> .agents/skills)
	$(info )
	$(info Variables:)
	$(info   CONFIG=Debug|Release   Build/test configuration (default: Debug))
	$(info   PROJECT=<name>         Scope unit or integration to a single test project)
	$(info   FILTER=<expr>          Pass --filter "<expr>" to dotnet test)
	$(info   BASE=<ref>             Git base ref for make affected)
	$(info   GODOT_PATH=<path>      Explicit Godot executable path for godot-locate / godot-import)
	$(info   PLATFORM=auto|win64|linux  Target platform for godot-install (default: auto))
	$(info   DESTINATION=<dir>      Target directory for godot-install / godot-install-templates)
	$(info   ORACLE_ACTION=<action> Oracle subcommand: status|sync-save|compose-review|validate-review|render-review)
	$(info   ARGS=<extra args>      Pass additional CLI arguments through)

lint:
	$(DOTNET) build tests/Pal.Game.Tests/Pal.Game.Tests.csproj --configuration $(CONFIG) --nologo -v minimal -t:Rebuild -p:BuildProjectReferences=true -p:RunAnalyzers=true -p:RunAnalyzersDuringBuild=true -p:EnableNETAnalyzers=true -p:NoWarn=NU1605 -p:WarningsAsErrors=PAL0007 "-p:CustomAfterMicrosoftCommonTargets=$(LINT_TARGETS)" $(ARGS)

lint-guard:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- test lint-guard $(ARGS)

affected:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- test affected $(BASE_ARG) $(ARGS)

check-map:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- test check-map $(ARGS)

check-arch:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- test check-arch $(ARGS)

check-ledger:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- test check-ledger $(ARGS)

godot-install:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- godot install --platform $(PLATFORM) $(DESTINATION_ARG) $(ARGS)

godot-install-templates:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- godot install-templates $(DESTINATION_ARG) $(ARGS)

godot-locate:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- godot locate $(GODOT_PATH_ARG) $(ARGS)

godot-import:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- godot import $(GODOT_PATH_ARG) $(ARGS)

inspect:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- inspect $(ARGS)

solve-battle:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- solve-battle $(ARGS)

oracle:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- oracle $(ORACLE_ACTION) $(ARGS)

sync-skills:
	$(DOTNET) run --project $(PAL_CLI_PROJ) --configuration $(CONFIG) -- sync-skills $(ARGS)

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
