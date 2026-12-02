#!/bin/bash
# End-to-end scenario: real helper + real AppHost + real netcoredbg, with fake_zed.py playing Zed.
# Usage: tests/e2e/run.sh <normal|crash|apphost-exits|launch-error|debugger-exits> <appHost csproj, relative to the repo root>
# Needs Docker running and no other AppHost using the sample's ports. Exit 0 = pass.
set -u
scenario=$1
apphost=$2
repo=$(cd "$(dirname "$0")/../.." && pwd)
here="$repo/tests/e2e"
log="${TMPDIR:-/tmp}/aspire-zed-helper.log"
helper="$repo/helper/AspireDebugHelper/bin/Debug/net10.0/AspireDebugHelper.dll"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

fail() { echo "FAIL [$scenario $apphost]: $*"; exit 1; }

dotnet build "$repo/helper/AspireDebugHelper" -nologo -v:q >"$work/build.txt" 2>&1 || { cat "$work/build.txt"; fail "helper build failed"; }

# `open` stub: the helper opens the dashboard with `open <url>`; record it instead of opening a browser tab.
mkdir "$work/bin"
printf '#!/bin/sh\necho "$@" >> "%s"\n' "$work/opened.txt" >"$work/bin/open"
chmod +x "$work/bin/open"

# Prints whatever this run left behind: processes from the sample or netcoredbg, the AppHost's DCP, new cache-* containers.
leftovers() {
  ps -axo pid=,command= | PAT1="$repo/sample/" PAT2="tools/netcoredbg" PAT3="--monitor ${apphost_pid:-none}" awk -v me=$$ '$1 != me && !index($0, "tests/e2e/run.sh") && (index($0, ENVIRON["PAT1"]) || index($0, ENVIRON["PAT2"]) || (index($0, "dcp") && index($0 " ", ENVIRON["PAT3"] " ")))' | cut -c1-200
  docker ps -a --format '{{.Names}}' | grep '^cache-' | grep -vxF -f "$work/containers-before.txt"
}

wait_no_leftovers() {
  for _ in $(seq 20); do
    left=$(leftovers)
    [ -z "$left" ] && { echo "no leftovers"; return 0; }
    sleep 2
  done
  echo "$left"
  fail "leftovers after 40 s"
}

run_once() {
  docker ps -a --format '{{.Names}}' | grep '^cache-' >"$work/containers-before.txt"
  : >"$work/opened.txt"
  log_offset=$(wc -c <"$log" 2>/dev/null || echo 0)
  apphost_pid=
  port=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])')

  # Started like the extension does: `dotnet AspireDebugHelper.dll` (the muxer runs it in this same process).
  PATH="$work/bin:$PATH" dotnet "$helper" --port "$port" --netcoredbg "$repo/tools/netcoredbg/netcoredbg" --workspace "$repo" &
  helper_pid=$!
  python3 "$here/fake_zed.py" "$port" "$apphost" "$repo/sample/Sample.Api/Program.cs" "$scenario" >"$work/zed.txt" 2>&1 &
  zed_pid=$!

  # Wait for fake Zed to finish, or (crash / apphost-exits) to reach the breakpoint.
  for _ in $(seq 300); do
    kill -0 $zed_pid 2>/dev/null || break
    grep -q AT_BREAKPOINT "$work/zed.txt" && break
    sleep 1
  done
  apphost_pid=$(tail -c +$((log_offset + 1)) "$log" | sed -n 's/.*apphost started, pid \([0-9]*\).*/\1/p' | head -1)
  echo "apphost pid: ${apphost_pid:-none}"

  case $scenario in
    crash)
      grep -q AT_BREAKPOINT "$work/zed.txt" || { cat "$work/zed.txt"; fail "never reached the breakpoint"; }
      kill -9 $helper_pid $zed_pid
      ;;
    apphost-exits)
      grep -q AT_BREAKPOINT "$work/zed.txt" || { cat "$work/zed.txt"; fail "never reached the breakpoint"; }
      killed_at=$(python3 -c 'import time; print(time.time())')
      kill -TERM "$apphost_pid"
      ;;
    debugger-exits)
      grep -q AT_BREAKPOINT "$work/zed.txt" || { cat "$work/zed.txt"; fail "never reached the breakpoint"; }
      dbg_pid=$(pgrep -P $helper_pid -f tools/netcoredbg)
      [ -n "$dbg_pid" ] || fail "no netcoredbg child of the helper"
      killed_at=$(python3 -c 'import time; print(time.time())')
      kill -9 $dbg_pid
      ;;
  esac
  wait $zed_pid 2>/dev/null
  zed_status=$?
  cat "$work/zed.txt"

  case $scenario in
    crash) ;;
    *) [ $zed_status -eq 0 ] || { kill -9 $helper_pid 2>/dev/null; fail "fake Zed failed"; } ;;
  esac
  if [ "$scenario" = apphost-exits ]; then
    terminated_at=$(sed -n 's/^PARENT_TERMINATED_AT //p' "$work/zed.txt")
    python3 -c "import sys; d=$terminated_at-$killed_at; print('terminated %.1fs after the AppHost was killed' % d); sys.exit(d > 15)" \
      || fail "terminated event later than 15 s"
  fi
  if [ "$scenario" = debugger-exits ]; then
    closed_at=$(sed -n 's/^CHILD_CLOSED_AT //p' "$work/zed.txt")
    python3 -c "import sys; d=$closed_at-$killed_at; print('child connection closed %.1fs after netcoredbg was killed' % d); sys.exit(d > 10)" \
      || fail "child connection closed later than 10 s"
    tail -c +$((log_offset + 1)) "$log" | grep "sessionTerminated sent for run session" || fail "sessionTerminated not reported"
  fi
  if [ "$scenario" = normal ]; then
    urls=$(cat "$work/opened.txt")
    [ "$(wc -l <"$work/opened.txt" | tr -d ' ')" = 1 ] && [[ $urls == *"/login?t="* ]] || fail "expected one dashboard URL opened, got: $urls"
    echo "opened: $urls"
  fi

  wait_no_leftovers
}

rounds=1
[ "$scenario" = normal ] && rounds=2 # a second run must work after the first one's cleanup
for round in $(seq $rounds); do
  echo "== $scenario $apphost (round $round)"
  run_once
done
echo "PASS [$scenario $apphost]"
