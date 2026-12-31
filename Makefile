.DEFAULT_GOAL := help

DOTNET ?= dotnet
CONFIG ?= Debug
PROJECT ?=
FILTER ?=
BASE ?=
GODOT_PATH ?=
PLATFORM ?= auto
DESTINATION ?=
CATEGORY ?=
SETS ?=
COMPARE_FULL ?=
SCENARIO ?=
PANEL ?= all
PHASE ?=
FROM ?=
FORMAT ?=
OUT ?=
ORACLE_ACTION ?= status
ONLY ?= all
OUT_DIR ?=
ASSETS_PCK_DIR ?=
VERSION ?=
VERSION_CODE ?=
SIGNING ?= debug
PREPARE_ASSETS ?=
EMBED_ASSETS ?=
JDK_HOME ?=
ANDROID_SDK ?=
TEMPLATES_DIR ?=
ARGS ?=

PAL_BUILD_PROJ := tools/Pal.Build/Pal.Build.csproj
PAL_BUILD_HOST_ARTIFACTS := .artifacts/pal-build-host
PAL_BUILD_RUN_ARGS := run --project $(PAL_BUILD_PROJ) --configuration $(CONFIG) --artifacts-path $(PAL_BUILD_HOST_ARTIFACTS) --
LINT_TARGETS := $(CURDIR)/tools/Pal.Build/Lint.targets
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

ifneq ($(strip $(CATEGORY)),)
CATEGORY_ARG := --category "$(CATEGORY)"
else
CATEGORY_ARG :=
endif

GAME_SET_ARGS := $(foreach set,$(SETS),--set "$(set)")
ifneq ($(strip $(COMPARE_FULL)),)
GAME_SET_ARGS += --compare-full "$(COMPARE_FULL)"
endif

ifneq ($(strip $(SCENARIO)),)
SCENARIO_ARG := --scenario "$(SCENARIO)"
else
SCENARIO_ARG :=
endif

ifneq ($(strip $(PHASE)),)
PHASE_ARG := --phase "$(PHASE)"
else
PHASE_ARG :=
endif

ifneq ($(strip $(FROM)),)
FROM_ARG := --from "$(FROM)"
else
FROM_ARG :=
endif

ifneq ($(strip $(FORMAT)),)
FORMAT_ARG := --format "$(FORMAT)"
else
FORMAT_ARG :=
endif

ifneq ($(strip $(OUT)),)
OUT_ARG := --out "$(OUT)"
else
OUT_ARG :=
endif

ifneq ($(strip $(OUT_DIR)),)
OUT_DIR_ARG := --out-dir "$(OUT_DIR)"
PACKAGE_OUT_ARG := --out "$(OUT_DIR)"
else
OUT_DIR_ARG :=
PACKAGE_OUT_ARG :=
endif

ifneq ($(strip $(ASSETS_PCK_DIR)),)
ASSETS_PCK_DIR_ARG := --assets-pck-dir "$(ASSETS_PCK_DIR)"
else
ASSETS_PCK_DIR_ARG :=
endif

ifneq ($(strip $(VERSION)),)
VERSION_ARG := --version "$(VERSION)"
else
VERSION_ARG :=
endif

ifneq ($(strip $(VERSION_CODE)),)
VERSION_CODE_ARG := --version-code "$(VERSION_CODE)"
else
VERSION_CODE_ARG :=
endif

SIGNING_ARG := --signing $(SIGNING)

ifeq ($(filter 1 true TRUE yes YES,$(strip $(PREPARE_ASSETS))),)
PREPARE_ASSETS_ARG :=
else
PREPARE_ASSETS_ARG := --prepare-assets
endif

ifeq ($(filter 1 true TRUE yes YES,$(strip $(EMBED_ASSETS))),)
EMBED_ASSETS_ARG :=
else
EMBED_ASSETS_ARG := --embed-assets
endif

ifneq ($(strip $(JDK_HOME)),)
JDK_HOME_ARG := --jdk-home "$(JDK_HOME)"
else
JDK_HOME_ARG :=
endif

ifneq ($(strip $(ANDROID_SDK)),)
ANDROID_SDK_ARG := --android-sdk "$(ANDROID_SDK)"
else
ANDROID_SDK_ARG :=
endif

ifneq ($(strip $(TEMPLATES_DIR)),)
TEMPLATES_DIR_ARG := --templates-dir "$(TEMPLATES_DIR)"
else
TEMPLATES_DIR_ARG :=
endif

UNIT_PROJ_core := tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj
UNIT_PROJ_gas := tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj
UNIT_PROJ_inventory := tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj
UNIT_PROJ_interaction := tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj
UNIT_PROJ_narrative := tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj
UNIT_PROJ_tabledata := tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj
UNIT_PROJ_rpg := tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj
UNIT_PROJ_analyzers := tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj
UNIT_PROJ_extract := tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj
UNIT_PROJ_solver := tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj
UNIT_PROJ_build := tests/Pal.Build.Tests/Pal.Build.Tests.csproj

INT_PROJ_extract := tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj
INT_PROJ_solver := tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj
INT_PROJ_build := tests/Pal.Build.Tests/Pal.Build.Tests.csproj

.PHONY: help lint unit integration game e2e ui-qa ui-qa-report full report ci-preflight ci-dotnet ci-prepare ci-game ci-shadow ci-gate ci-verify ci-recovery lint-guard affected check-map check-arch check-ledger tabledata-gen check-tabledata tabledata-setup-git-diff godot-install godot-install-templates godot-locate godot-import demo-verify inspect solve-battle oracle sync-skills assets-stage assets-prepare assets-pack assets-status assets-audit assets-inspect package-win64 package-android android-doctor

help:
	$(info godot-pal cross-platform Makefile)
	$(info )
	$(info Targets:)
	$(info   make help                     Show this task directory)
	$(info   make lint                     Rebuild Pal.Game + Pal.Game.Tests with mandatory analyzers (no engine))
	$(info   make unit                     Run pure-.NET unit tests (PROJECT=core|gas|inventory|interaction|narrative|tabledata|rpg|analyzers|extract|solver|build))
	$(info   make integration              Run integration tests (PROJECT=extract|solver|build|prepare))
	$(info   make game                     Run Pal.Game.Tests with lint and engine lock; ARGS=--export-manifest exports a full inventory)
	$(info   make e2e                      Run real-GPU YAML end-to-end regression scenarios (SCENARIO=<name>, PHASE=<idx>))
	$(info   make ui-qa                    Capture local UI review (PANEL=all|title|menu|status|equip|shop|system|slots|items|magic, ASSETS_PCK_DIR=<dir>))
	$(info   make ui-qa-report             Rebuild local HTML and JSON from FROM=<ui-qa run dir>)
	$(info   make full                     Run L3: preflight, ledger, solution build, resource lint, .NET, Prepare and Game)
	$(info   make report                   Render Markdown report from run-summary.json & TRX (FROM=<dir>, FORMAT=pr-comment|summary))
	$(info   make ci-preflight             Check unit boundaries, repository hygiene including LFS, and affected map)
	$(info   make ci-dotnet                Run CI Job 1 (guards + solution build + unit with coverage + pure-.NET integration + JUnit/summary))
	$(info   make ci-prepare               Run CI Job 2 (Prepare integration tests with JUnit/summary))
	$(info   make ci-game                  Run CI Job 3 (Pal.Game.Tests headless suite with JUnit/blame-hang/summary))
	$(info   make ci-shadow                Actions PR job only: write a shadow preview from FROM=<isolated download dir>)
	$(info   make ci-gate                  Actions PR job only: strictly verify bound results from FROM=<isolated download dir>)
	$(info   make ci-verify                Actions default-branch workflow_run only: verify latest run, monotone ci:full, recovery & shadow sources)
	$(info   make ci-recovery              Preview restrictions only (ARGS="--affected Menu --incident ..."; never authorizes a merge))
	$(info   make affected                 Plan and run impact checks (BASE=<ref>, OUT=<fresh-dir>, ARGS=--explain|--all))
	$(info   make check-map                Verify MSBuild dependency graph and tests/affected-map.json)
	$(info   make check-arch               Run project guardrails, repo hygiene, map self-check, ledger, analyzer tests, and solution build)
	$(info   make check-ledger             Verify capability & asset ledgers have zero drift (ARGS=--update))
	$(info   make tabledata-gen            Generate C# code & JSON tables via vendored Luban (UTF-8 no-BOM, LF))
	$(info   make check-tabledata          Verify double-run Luban determinism and zero drift against committed outputs)
	$(info   make tabledata-setup-git-diff Configure local repo Git diff.xlsx.textconv & cachetextconv for .xlsx workbooks)
	$(info   make lint-guard               Run Pal.Build resource-lint guard and self-tests)
	$(info   make godot-install            Download and verify pinned Godot 4.7.2-stable mono)
	$(info   make godot-install-templates  Download and install pinned Godot 4.7.2-stable mono export templates)
	$(info   make godot-locate             Resolve and verify pinned Godot executable version)
	$(info   make godot-import             Warm Godot --headless --editor --import cache for Pal.Game & Pal.Game.Tests)
	$(info   make demo-verify              Run worktree-locked headless Pal.Rpg.Demo interaction self-verification)
	$(info   make inspect                  Pure-.NET read-only world/script/map/corpus query (no Godot lock))
	$(info   make solve-battle             Validate arguments and run offline battle solver CLI)
	$(info   make oracle                   Run out-of-repo Reference Oracle comparison/sync/review (ORACLE_ACTION=...))
	$(info   make sync-skills              Idempotently bridge .claude/skills -> .agents/skills)
	$(info   make assets-stage             Stage and closure-audit 12-domain modern assets into shared local cache)
	$(info   make assets-prepare           Prepare 12-domain offline native assets (with raw-asset closure audit) or single domain)
	$(info   make assets-pack              Build canonical external .pck asset packs (ONLY=assets|audio|all))
	$(info   make assets-status            Validate external .pck packs and report readiness status)
	$(info   make assets-audit             Run pure-.NET raw-asset campaign closure audit against raw archives)
	$(info   make assets-inspect           Inspect PAL_RAW_DATA_DIR archive inventory with strict path redaction)
	$(info   make package-win64            Build, audit, and smoke-test Windows x64 shell or local embedded package (EMBED_ASSETS=1))
	$(info   make package-android          Build and audit Android arm64-v8a shell or local embedded APK (EMBED_ASSETS=1, SIGNING=debug|release))
	$(info   make android-doctor           Read-only check for Android CLI toolchain (JDK 17, SDK 36, Godot templates))
	$(info )
	$(info Variables:)
	$(info   CONFIG=Debug|Release   Build/test configuration (default: Debug))
	$(info   PROJECT=<name>         Scope unit or integration to a single test project)
	$(info   FILTER=<expr>          Pass --filter "<expr>" to dotnet test / Pal.Build)
	$(info   CATEGORY=<name>        Pass --category "<name>" to make game)
	$(info   SETS="Smoke Menu"      Run a union of Game business sets; independent of CATEGORY)
	$(info   COMPARE_FULL=<dir>     Compare SETS with a full inventory at the same clean commit)
	$(info   SCENARIO=<name|path>   Pass --scenario "<name|path>" to make e2e)
	$(info   PHASE=<index>          Pass --phase "<index>" to make e2e)
	$(info   FROM=<dir>             Pass --from "<dir>" to report / ci-shadow / ci-gate)
	$(info   FORMAT=pr-comment|summary  Pass --format "<fmt>" to make report)
	$(info   OUT=<path>             Pass --out "<path>" to Pal.Build / make report)
	$(info   BASE=<ref>             Git base ref for make affected)
	$(info   GODOT_PATH=<path>      Explicit Godot executable path)
	$(info   PLATFORM=auto|win64|linux  Target platform for godot-install (default: auto))
	$(info   DESTINATION=<dir>      Target directory for godot-install / godot-install-templates)
	$(info   ORACLE_ACTION=<action> Oracle subcommand: status|sync-save|compose-review|validate-review|render-review)
	$(info   ONLY=assets|audio|all  Pack subset for assets-pack (default: all))
	$(info   OUT_DIR=<dir>          Output directory for assets-pack / package-win64 / package-android)
	$(info   ASSETS_PCK_DIR=<dir>   Explicit external pack directory for assets-status / assets-audit)
	$(info   VERSION=<ver>          Package version tag for package-win64 / package-android (default: v0.0.0-dev.<sha>))
	$(info   VERSION_CODE=<int>     Explicit Android versionCode for package-android (default: UTC monotonic positive int))
	$(info   SIGNING=debug|release  Android signing mode for package-android (default: debug; release fails closed))
	$(info   PREPARE_ASSETS=1       Auto-prepare offline native assets before package-win64 (shell mode only))
	$(info   EMBED_ASSETS=1         Embed pre-staged 12-domain modern assets into local-only package-win64 / package-android (DO NOT DISTRIBUTE))
	$(info   JDK_HOME=<dir>         Explicit JDK 17 home for android-doctor / package-android)
	$(info   ANDROID_SDK=<dir>      Explicit Android SDK root for android-doctor / package-android)
	$(info   TEMPLATES_DIR=<dir>    Explicit Godot export templates dir for android-doctor / package-android)
	$(info   ARGS=<extra args>      Pass additional CLI arguments through)

lint:
	$(DOTNET) build tests/Pal.Game.Tests/Pal.Game.Tests.csproj --configuration $(CONFIG) --nologo -v minimal -t:Rebuild -p:BuildProjectReferences=true -p:RunAnalyzers=true -p:RunAnalyzersDuringBuild=true -p:EnableNETAnalyzers=true -p:NoWarn=NU1605 -p:WarningsAsErrors=PAL0007 "-p:CustomAfterMicrosoftCommonTargets=$(LINT_TARGETS)" $(ARGS)

lint-guard:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test lint-guard $(ARGS)

affected:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test affected $(BASE_ARG) $(FILTER_ARG) $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

check-map:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test check-map $(ARGS)

check-arch:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test check-arch $(OUT_ARG) $(ARGS)

check-ledger:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test check-ledger $(ARGS)

tabledata-gen:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) tabledata gen $(OUT_ARG) $(ARGS)

check-tabledata:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) tabledata check $(OUT_ARG) $(ARGS)

tabledata-setup-git-diff:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) tabledata setup-git-diff $(OUT_ARG) $(ARGS)

game:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test game $(CATEGORY_ARG) $(GAME_SET_ARGS) $(FILTER_ARG) $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

ui-qa:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test ui-qa --panel "$(PANEL)" $(GODOT_PATH_ARG) $(ASSETS_PCK_DIR_ARG) $(OUT_ARG) $(ARGS)

ui-qa-report:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test ui-qa-report $(FROM_ARG)

e2e:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test e2e --gpu $(SCENARIO_ARG) $(PHASE_ARG) $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

full:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test full $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

report:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) report $(FROM_ARG) $(FORMAT_ARG) $(OUT_ARG) $(ARGS)

ci-preflight:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci preflight $(OUT_ARG) $(ARGS)

ci-dotnet:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci dotnet $(OUT_ARG) $(ARGS)

ci-prepare:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci prepare $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

ci-game:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci game $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

ci-shadow:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci shadow $(FROM_ARG) $(OUT_ARG) $(ARGS)

ci-gate:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci gate $(FROM_ARG) $(OUT_ARG) $(ARGS)

ci-verify:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci verify $(OUT_ARG) $(ARGS)

ci-recovery:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) ci recovery $(OUT_ARG) $(ARGS)

godot-install:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) godot install --platform $(PLATFORM) $(DESTINATION_ARG) $(ARGS)

godot-install-templates:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) godot install-templates $(DESTINATION_ARG) $(ARGS)

godot-locate:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) godot locate $(GODOT_PATH_ARG) $(ARGS)

godot-import:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) godot import $(GODOT_PATH_ARG) $(ARGS)

demo-verify:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) demo verify $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)

inspect:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) inspect $(ARGS)

solve-battle:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) solve-battle $(ARGS)

oracle:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) oracle $(ORACLE_ACTION) $(ARGS)

sync-skills:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) sync-skills $(ARGS)

assets-stage:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) assets stage $(GODOT_PATH_ARG) $(ARGS)

assets-prepare:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) assets prepare $(GODOT_PATH_ARG) $(ARGS)

assets-pack:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) assets pack --only $(ONLY) $(OUT_DIR_ARG) $(GODOT_PATH_ARG) $(ARGS)

assets-status:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) assets status $(ASSETS_PCK_DIR_ARG) $(ARGS)

assets-audit:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) assets audit $(ASSETS_PCK_DIR_ARG) $(ARGS)

assets-inspect:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) assets inspect $(ARGS)

package-win64:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) package win64 $(VERSION_ARG) $(PREPARE_ASSETS_ARG) $(EMBED_ASSETS_ARG) $(PACKAGE_OUT_ARG) $(GODOT_PATH_ARG) $(ARGS)

package-android:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) package android $(VERSION_ARG) $(VERSION_CODE_ARG) $(SIGNING_ARG) $(EMBED_ASSETS_ARG) $(PACKAGE_OUT_ARG) $(GODOT_PATH_ARG) $(JDK_HOME_ARG) $(ANDROID_SDK_ARG) $(TEMPLATES_DIR_ARG) $(ARGS)

android-doctor:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) android doctor $(JDK_HOME_ARG) $(ANDROID_SDK_ARG) $(TEMPLATES_DIR_ARG) $(ARGS)

ifeq ($(strip $(PROJECT)),)
unit:
	$(DOTNET) test $(UNIT_PROJ_core) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_gas) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_inventory) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_interaction) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_narrative) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_tabledata) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_rpg) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_analyzers) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_extract) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_solver) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
	$(DOTNET) test $(UNIT_PROJ_build) --configuration $(CONFIG) --settings $(UNIT_SETTINGS) --nologo -v minimal $(FILTER_ARG) $(ARGS)
else
UNIT_SELECTED := $(UNIT_PROJ_$(PROJECT))
ifeq ($(strip $(UNIT_SELECTED)),)
unit:
	$(error Unknown unit PROJECT='$(PROJECT)'. Expected: core, gas, inventory, interaction, narrative, tabledata, rpg, analyzers, extract, solver, build)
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
ifeq ($(strip $(PROJECT)),prepare)
integration:
	$(DOTNET) $(PAL_BUILD_RUN_ARGS) test integration --project prepare $(FILTER_ARG) $(GODOT_PATH_ARG) $(OUT_ARG) $(ARGS)
else
INT_SELECTED := $(INT_PROJ_$(PROJECT))
ifeq ($(strip $(INT_SELECTED)),)
integration:
	$(error Unknown integration PROJECT='$(PROJECT)'. Expected: extract, solver, build, prepare)
else
integration:
	$(DOTNET) test $(INT_SELECTED) --configuration $(CONFIG) --nologo -v minimal $(FILTER_ARG) $(ARGS)
endif
endif
endif
