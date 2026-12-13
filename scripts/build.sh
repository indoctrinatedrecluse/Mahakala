#!/usr/bin/env bash
set -euo pipefail

run_app=false
run_tests=false

usage() {
    cat <<'EOF'
Usage: ./scripts/build.sh [-test|--test] [-run|--run]

Builds the Mahakala solution. Pass -test to run the test suite or -run to
launch the desktop app after a successful build.
EOF
}

for arg in "$@"; do
    case "$arg" in
        -test|--test)
            run_tests=true
            ;;
        -run|--run)
            run_app=true
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            printf 'Unknown option: %s\n' "$arg" >&2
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

# The Windows .NET CLI expects Windows paths when launched from Cygwin.
if [[ "$(uname -s)" == CYGWIN* ]] && command -v cygpath >/dev/null 2>&1; then
    solution="$(cygpath -w "$solution")"
    project="$(cygpath -w "$project")"
fi

dotnet build "$solution"

if [[ "$run_tests" == true ]]; then
    dotnet test --no-build "$solution"
fi

if [[ "$run_app" == true ]]; then
    dotnet run --no-build --project "$project"
fi
