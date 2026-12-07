#!/usr/bin/env bash
# Recompile in the open editor through the Pipeline package; returns only when the editor is ready
# to run tests against the NEW code.
# Exit 0 = compiled (or up to date), 1 = compile errors (printed), 2 = no verdict (unreachable / timed out).
#
# Protocol (from com.unity.pipeline's RecompileCommand):
#   1. `recompile` answers synchronously: compiling | up_to_date | failed. It resets the status
#      file to "triggered" first, so a later "completed" belongs to THIS compile.
#   2. While compiling, poll `recompile_status` until "completed" (with its own error list).
#   3. A successful compile is followed by a domain reload; tests started during it run the old
#      code. Wait until `editor_status` reports neither compiling nor a reload in progress.
set -uo pipefail

ARGS=(--caller plugin --skill unity-cli --no-banner --format json)

field()
{
    python -c "import json,sys; d=json.load(sys.stdin)['data']['result']; d=json.loads(d) if isinstance(d,str) else d; print(d.get('$1',''))" 2>/dev/null
}

wait_for_ready()
{
    for _ in $(seq 1 120); do
        sleep 1
        local status
        status=$(unity command editor_status "${ARGS[@]}" 2>/dev/null) || continue
        if [[ "$(field compiling <<< "$status")" == "False" && "$(field domainReloadInProgress <<< "$status")" == "False" ]]; then
            return 0
        fi
    done
    echo "No verdict: editor did not finish reloading" >&2
    exit 2
}

print_errors()
{
    unity command recompile_status "${ARGS[@]}" 2>/dev/null | python -c '
import json, sys
result = json.loads(json.load(sys.stdin)["data"]["result"])
for error in result.get("errors") or []:
    print(error if isinstance(error, str) else json.dumps(error))
'
}

response=$(unity command recompile "${ARGS[@]}" 2>/dev/null)
if [[ $? -ne 0 ]]; then
    # Typically "Main thread operation timed out": a large import while the editor is in the
    # background. Retry, or pass focus: unity command recompile --focus true (steals the window).
    echo "No verdict: the recompile request failed (editor busy or unreachable)" >&2
    exit 2
fi
started=$(field status <<< "$response")
case "$started" in
    up_to_date)
        echo "Compile OK (up to date)"
        exit 0
        ;;
    failed)
        echo "Compile FAILED (errors standing; see: unity command console --level error)"
        exit 1
        ;;
    compiling)
        ;;
    *)
        echo "No verdict: unexpected recompile response '$started'" >&2
        exit 2
        ;;
esac

for _ in $(seq 1 240); do
    sleep 1
    report=$(unity command recompile_status "${ARGS[@]}" 2>/dev/null) || continue   # connection drops during reload
    [[ "$(field status <<< "$report")" == "completed" ]] || continue

    if [[ "$(field failed <<< "$report")" == "True" ]]; then
        echo "Compile FAILED"
        print_errors
        exit 1
    fi

    wait_for_ready
    echo "Compile OK (completed, domain reloaded)"
    exit 0
done

echo "No verdict: recompile did not finish in 240 s" >&2
exit 2
