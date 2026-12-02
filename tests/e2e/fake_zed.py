#!/usr/bin/env python3
# Plays Zed's role against the helper: parent session -> startDebugging -> child session -> breakpoint hit.
# Usage: fake_zed.py <port> <appHost> <source file> <scenario>
#   normal         stop at the breakpoint, then stop the session like Zed does (child first, then parent terminate)
#   crash          stop at the breakpoint, print AT_BREAKPOINT and hold (run.sh kills everything)
#   apphost-exits  stop at the breakpoint, print AT_BREAKPOINT, wait for the parent's `terminated` event
#   launch-error   expect the parent's launch to fail, and a child launch with an unknown session id to fail
#   debugger-exits stop at the breakpoint, print AT_BREAKPOINT, expect the helper to close the child connection
#                  (run.sh kills netcoredbg), then stop the session like Zed does
import json, queue, socket, sys, threading, time

PORT, APPHOST, SOURCE, SCENARIO = int(sys.argv[1]), sys.argv[2], sys.argv[3], sys.argv[4]


def fail(msg):
    print("FAIL:", msg, flush=True)
    sys.exit(1)


class Conn:
    def __init__(s):
        for _ in range(100):
            try:
                s.sock = socket.create_connection(("127.0.0.1", PORT))
                break
            except OSError:
                time.sleep(0.2)
        else:
            fail("cannot connect to the helper")
        s.f = s.sock.makefile("rb")
        s.seq = 0
        s.q = queue.Queue()

    def close(s):
        # shutdown, not just close: the reader thread's makefile() keeps the socket open otherwise
        s.sock.shutdown(socket.SHUT_RDWR)
        s.sock.close()

    def _send(s, msg):
        s.seq += 1
        body = json.dumps({"seq": s.seq, **msg}).encode()
        s.sock.sendall(b"Content-Length: %d\r\n\r\n" % len(body) + body)

    def send(s, cmd, args=None):
        s._send({"type": "request", "command": cmd, "arguments": args or {}})

    def respond(s, req):
        s._send({"type": "response", "request_seq": req["seq"], "success": True, "command": req["command"]})

    def read(s):
        n = 0
        while line := s.f.readline().strip():
            if line.lower().startswith(b"content-length:"):
                n = int(line.split(b":")[1])
        return json.loads(s.f.read(n)) if n else None

    def pump(s):
        # Read in the background; None marks the end of the connection.
        def loop():
            while True:
                try:
                    m = s.read()
                except OSError:
                    m = None
                s.q.put(m)
                if m is None:
                    return
        threading.Thread(target=loop, daemon=True).start()

    def next(s, timeout):
        try:
            return s.q.get(timeout=max(timeout, 0.01))
        except queue.Empty:
            return None


def show(prefix, m):
    if m.get("event") == "output":
        print(prefix, m["body"].get("output", ""), end="", flush=True)


def wait_closed(conn, timeout, what):
    deadline = time.time() + timeout
    while time.time() < deadline:
        m = conn.next(deadline - time.time())
        if m is None and time.time() < deadline:
            return
        if m is not None:
            show("[api]", m)
    fail(f"timed out waiting for {what}")


def wait_parent(pred, timeout, what):
    deadline = time.time() + timeout
    while time.time() < deadline:
        m = parent.next(deadline - time.time())
        if m is None:
            if time.time() < deadline:
                fail(f"parent connection closed while waiting for {what}")
            break
        show("[apphost]", m)
        if pred(m):
            return m
    fail(f"timed out waiting for {what}")


parent = Conn()
parent.pump()
parent.send("initialize", {"adapterID": "Aspire"})
parent.send("launch", {"appHost": "does/not/exist.csproj" if SCENARIO == "launch-error" else APPHOST})
parent.send("configurationDone")

if SCENARIO == "launch-error":
    r = wait_parent(lambda m: m.get("type") == "response" and m["command"] == "launch", 60, "the launch response")
    print("launch response:", r["success"], r.get("message", ""), flush=True)
    if r["success"]:
        fail("launch succeeded")
    expected = '"appHost" does not point to an Aspire AppHost project:'
    if not r.get("message", "").startswith(expected):
        fail(f"unexpected message, wanted it to start with {expected}")
    # A child session for a run session the helper doesn't know: error, then the helper closes the connection.
    child = Conn()
    child.pump()
    child.send("initialize", {"adapterID": "coreclr"})
    child.send("launch", {"aspireSessionId": "bogus", "name": "Bogus"})
    deadline = time.time() + 15
    while True:
        m = child.next(deadline - time.time())
        if m is None:
            fail("no launch response for the unknown session")
        if m.get("type") == "response" and m["command"] == "launch":
            break
    print("child launch response:", m["success"], m.get("message", ""), flush=True)
    if m["success"]:
        fail("child launch with an unknown session id succeeded")
    wait_closed(child, 5, "the helper to close the unknown child session")
    print("unknown child session closed", flush=True)
    # Zed ends the session after a failed launch.
    parent.send("disconnect", {"restart": False})
    wait_parent(lambda m: m.get("type") == "response" and m["command"] == "disconnect", 15, "the disconnect response")
    print("PASS", flush=True)
    sys.exit(0)

req = wait_parent(lambda m: m.get("type") == "request" and m["command"] == "startDebugging", 180, "startDebugging")
parent.respond(req)
child_cfg = req["arguments"]["configuration"]
print("startDebugging received:", child_cfg, flush=True)

child = Conn()
child.pump()
child.send("initialize", {"adapterID": "coreclr", "linesStartAt1": True, "columnsStartAt1": True, "pathFormat": "path"})
child.send("launch", child_cfg)
child.send("setBreakpoints", {"source": {"path": SOURCE}, "breakpoints": [{"line": 1}]})
child.send("configurationDone")

deadline = time.time() + 120
top = None
while time.time() < deadline and top is None:
    m = child.next(deadline - time.time())
    if m is None:
        fail("child connection closed before the breakpoint was hit")
    if m.get("type") == "response":
        print("child response:", m["command"], m["success"], m.get("message", ""), flush=True)
    show("[api]", m)
    if m.get("event") == "stopped":
        print("STOPPED:", m["body"], flush=True)
        if m["body"].get("reason") != "breakpoint":
            fail("stopped for a reason other than the breakpoint")
        child.send("stackTrace", {"threadId": m["body"]["threadId"]})
    if m.get("type") == "response" and m["command"] == "stackTrace":
        top = m["body"]["stackFrames"][0]
        print("TOP FRAME:", top["name"], top.get("source", {}).get("path"), top["line"], flush=True)
if top is None:
    fail("timed out waiting for the breakpoint")
if top["line"] != 1:
    fail("top frame is not line 1")

if SCENARIO == "crash":
    print("AT_BREAKPOINT", flush=True)
    time.sleep(600)

if SCENARIO == "apphost-exits":
    print("AT_BREAKPOINT", flush=True)
    wait_parent(lambda m: m.get("event") == "terminated", 60, "the parent's terminated event")
    print("PARENT_TERMINATED_AT %.3f" % time.time(), flush=True)
    # Zed then ends the session: children first, then the parent.
    child.close()
    parent.send("disconnect", {"restart": False})
    wait_parent(lambda m: m.get("type") == "response" and m["command"] == "disconnect", 30, "the disconnect response")
    print("PASS", flush=True)
    sys.exit(0)

if SCENARIO == "debugger-exits":
    print("AT_BREAKPOINT", flush=True)
    wait_closed(child, 30, "the helper to close the child connection")
    print("CHILD_CLOSED_AT %.3f" % time.time(), flush=True)
    parent.send("terminate", {"restart": False})
    t = time.time()
    wait_parent(lambda m: m.get("type") == "response" and m["command"] == "terminate", 30, "the terminate response")
    print("parent terminate answered after %.1fs" % (time.time() - t), flush=True)
    print("PASS", flush=True)
    sys.exit(0)

# normal: mimic Zed's Stop: child terminate, close child; parent terminate, then Zed kills the adapter process.
child.send("terminate", {"restart": False})
time.sleep(1)
child.close()
parent.send("terminate", {"restart": False})
t = time.time()
wait_parent(lambda m: m.get("type") == "response" and m["command"] == "terminate", 30, "the terminate response")
elapsed = time.time() - t
print("parent terminate answered after %.1fs" % elapsed, flush=True)
if elapsed > 3:
    fail("parent terminate took longer than 3 s")
print("PASS", flush=True)
