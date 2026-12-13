#!/usr/bin/env bash
set -euo pipefail

configuration="Debug"
run_app=false
run_tests=false
skip_tests=false
skip_build=false
do_clean=false
do_restore=false
do_publish=false
verbose_log=false

usage() {
    cat <<'EOF'
Usage: ./scripts/build.sh [OPTIONS]

Options:
  -c, --configuration <Debug|Release>  Build configuration (default: Debug)
  -t, -test, --test                    Run test suite after build
  --skip-tests                         Skip tests even if --test is passed
  --skip-build                         Skip building the solution
  --clean                              Clean solution before building
  --restore                            Explicitly restore NuGet packages
  --publish                            Publish Mahakala.App to artifacts/publish/<Config>
  -v, --verbose                        Use normal MSBuild verbosity
  -r, -run, --run                      Launch Mahakala.App after build
  -h, --help                           Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        -c|--configuration)
            configuration="${2:-Debug}"
            shift 2
            ;;
        -t|-test|--test)
            run_tests=true
            shift
            ;;
        --skip-tests)
            skip_tests=true
            shift
            ;;
        --skip-build)
            skip_build=true
            shift
            ;;
        --clean)
            do_clean=true
            shift
            ;;
        --restore)
            do_restore=true
            shift
            ;;
        --publish)
            do_publish=true
            shift
            ;;
        -v|--verbose)
            verbose_log=true
            shift
            ;;
        -r|-run|--run)
            run_app=true
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            printf 'Unknown option: %s\n' "$1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd -- "$script_dir/.." && pwd)"
solution="$repo_root/Mahakala.slnx"
project="$repo_root/src/Mahakala.App/Mahakala.App.csproj"

if ! command -v dotnet >/dev/null 2>&1; then
    printf 'The .NET SDK was not found. Install the SDK required by this repository and ensure dotnet is on PATH.\n' >&2
    exit 1
fi

if [[ "$(uname -s)" == CYGWIN* ]] && command -v cygpath >/dev/null 2>&1; then
    solution="$(cygpath -w "$solution")"
    project="$(cygpath -w "$project")"
fi

verbosity="minimal"
if [[ "$verbose_log" == true ]]; then
    verbosity="normal"
fi

printf 'Mahakala Build Script\n'
printf '  Repository    : %s\n' "$repo_root"
printf '  Solution      : %s\n' "$solution"
printf '  Configuration : %s\n' "$configuration"
printf '  .NET SDK      : %s\n' "$(dotnet --version)"

if [[ "$do_clean" == true ]]; then
    printf '\n=== Cleaning solution (%s) ===\n' "$configuration"
    dotnet clean "$solution" -c "$configuration" -v "$verbosity"
fi

if [[ "$do_restore" == true ]]; then
    printf '\n=== Restoring NuGet packages ===\n'
    dotnet restore "$solution" -v "$verbosity"
fi

if [[ "$skip_build" == false ]]; then
    printf '\n=== Building solution (%s) ===\n' "$configuration"
    if [[ "$do_restore" == true ]]; then
        dotnet build "$solution" -c "$configuration" -v "$verbosity" --no-restore
    else
        dotnet build "$solution" -c "$configuration" -v "$verbosity"
    fi
else
    printf 'Skipping build (--skip-build).\n'
fi

if [[ "$run_tests" == true && "$skip_tests" == false ]]; then
    printf '\n=== Running test suite (%s) ===\n' "$configuration"
    if [[ "$skip_build" == false ]]; then
        dotnet test "$solution" -c "$configuration" -v "$verbosity" --no-build
    else
        dotnet test "$solution" -c "$configuration" -v "$verbosity"
    fi
elif [[ "$skip_tests" == true ]]; then
    printf 'Skipping tests (--skip-tests).\n'
fi

if [[ "$do_publish" == true ]]; then
    printf '\n=== Publishing Mahakala.App (%s) ===\n' "$configuration"
    publish_dir="$repo_root/artifacts/publish/$configuration"
    dotnet publish "$project" -c "$configuration" -o "$publish_dir" -v "$verbosity"
    printf 'Published output: %s\n' "$publish_dir"
fi

if [[ "$run_app" == true ]]; then
    printf '\n=== Launching Mahakala.App (%s) ===\n' "$configuration"
    dotnet run --no-build -c "$configuration" --project "$project"
fi
