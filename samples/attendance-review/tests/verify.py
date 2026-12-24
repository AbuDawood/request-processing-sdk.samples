"""Black-box acceptance checks against two real .NET processes and fresh SQLite stores."""
import concurrent.futures
import hashlib
import json
import ssl
import os
from pathlib import Path
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
os.chdir(ROOT)
PORT = int(os.environ.get("DEMO_PORT", "5620"))
RUN = "test-" + uuid4().hex[:10]
LOCAL = ROOT / ".local" / "runs" / RUN
HOSTS = ["Attendance", "Review"]
PROCESSES = {}
START = time.monotonic()
KEY = None


def emit(*parts):
    print(round(time.monotonic() - START, 2), *parts, flush=True)


def command(host, name=RUN, port=PORT):
    api = HOSTS[host] + ".Api"
    return ["dotnet", f"src/{api}/bin/Release-Remote/net10.0/{api}.dll", "--run", name, "--port", str(port),
            "--reminder", "2", "--deadline", "9"]


def init():
    for host in range(2):
        subprocess.run(command(host) + ["--setup", "true"], check=True, timeout=40)


def call(path, body=None, actor="admin", owner=False, expected=(200,), timeout=15):
    url = f"http://127.0.0.1:{PORT if owner else PORT + 1}/" + path
    headers = {"Content-Type": "application/json"}
    if actor:
        headers["X-Admin-Id"] = actor
    if owner and path.split("?", 1)[0].split("/", 1)[0] == "simulation":
        headers["X-Run-Key"] = KEY
    req = Request(url, data=json.dumps(body).encode() if body is not None else None, headers=headers)
    try:
        response = urlopen(req, timeout=timeout)
    except HTTPError as error:
        response = error
    with response:
        data = response.read()
        if body is None and path.split("?", 1)[0] == "api/simulation" and response.status == 503 and 503 not in expected:
            raise ConnectionError("Simulation host unavailable")
        assert response.status in expected, (path, response.status, data[:300])
        if response.status >= 400:
            return response.status
        return json.loads(data) if data else True


def wait(probe, seconds=45):
    end = time.monotonic() + seconds
    last = None
    while time.monotonic() < end:
        for host, proc in PROCESSES.items():
            assert proc.poll() is None, (host, "stopped", LOCAL)
        try:
            last = probe()
            if last:
                return last
        except (URLError, ConnectionError, TimeoutError):
            pass
        time.sleep(.18)
    raise TimeoutError((probe.__code__.co_firstlineno, last, LOCAL))


def start(host):
    with (LOCAL / (HOSTS[host] + ".log")).open("ab") as log:
        PROCESSES[host] = subprocess.Popen(command(host), stdout=log, stderr=subprocess.STDOUT)
    def ready():
        status = call("health", actor=None, owner=host == 0)
        assert status == {"name": RUN, "port": PORT, "host": HOSTS[host]}, "Different run or listener"
        return True
    wait(ready)


def stop(host):
    proc = PROCESSES.pop(host)
    proc.terminate()
    proc.wait(timeout=15)


def sim(cmd=None):
    return call("api/simulation" + ("/" + cmd if cmd else ""), {} if cmd else None)


def batch(scenario, n=1, mode="manual", version=1, cap=1500, rate=100, delay=0, owner=False):
    body = dict(limit=n, seed=47, mode=mode, version=version, cap=cap, rate=rate,
                delay=delay, weights={scenario: 1} if isinstance(scenario, str) else scenario)
    return call("simulation" if owner else "api/simulation", body, owner=owner)["id"]


def rows(run):
    return call("api/simulation?run=" + run)["rows"]


def detail(key, actor="admin"):
    return call("api/requests/" + key, actor=actor)


def one(scenario, version=1, mode="manual"):
    run = batch(scenario, version=version, mode=mode)
    items = wait(lambda: [r for r in rows(run) if r["request"]])
    return detail(items[0]["id"])


def act(d, actor="manager", signal="approve", reason=None, expected=(200,)):
    return call("api/requests/" + d["id"] + "/action",
                dict(revision=d["revision"], signal=signal, reason=reason), actor, expected=expected)


def closed(d, status="Approved"):
    wait(lambda: detail(d["id"])["operation"] == "Succeeded")
    d = detail(d["id"])
    m = d["movement"]
    assert d["status"] == m["status"] == status
    assert m["effects"] == m["notices"] == m["day"]["recomputations"] == 1
    assert m["day"]["counted"] == int(status == "Approved")
    assert d["correlation"] == m["correlation"] == d["receipt"]["correlation"]
    assert d["decisionKey"] == d["receipt"]["key"] == m["decisionKey"]
    binding = d["binding"]
    assert (binding["application"], binding["serviceId"], binding["operation"], binding["version"]) == (
        "attendance", "movements", "presence.apply-decision", 1)
    return d


def verify_service_boundary():
    pin = json.loads((LOCAL / "installation.json").read_text())["BusinessHash"]
    peer = ("127.0.0.1", PORT + 2)
    certificate = ssl.get_server_certificate(peer, timeout=5)
    actual = hashlib.sha256(ssl.PEM_cert_to_DER_cert(certificate)).hexdigest().upper()
    assert actual == pin
    tls = ssl.create_default_context(cadata=certificate)
    path = "remote/v1/attendance/manifest"
    call(path, owner=True, expected=(404,))
    # Neither anonymous access nor the local simulator key authorizes private operations.
    for headers in ({}, {"X-Run-Key": KEY}):
        request = Request(f"https://127.0.0.1:{PORT + 2}/{path}", headers=headers)
        try:
            with urlopen(request, timeout=5, context=tls):
                raise AssertionError("Unenrolled access to business manifest")
        except HTTPError as error:
            assert error.code in (401, 403), error.code
    for service in ("referrals/", ""):
        target = f"remote/v1/attendance/{service}presence.apply-decision/1/invoke"
        request = Request(f"https://127.0.0.1:{PORT + 2}/{target}", data=b"{}", method="POST")
        try:
            with urlopen(request, timeout=5, context=tls):
                raise AssertionError("Unexpected decision route")
        except HTTPError as error:
            assert error.code == 404, error.code
    emit("Pinned HTTPS, service routes and anonymous/simulator denial passed")


def verify_host(host, mode):
    subprocess.run(command(host) + ["--verify", mode], check=True, timeout=35)


def smoke():
    verify_service_boundary()
    d = one("duplicate")
    wait(lambda: any(row["event"] == "Duplicate" for row in detail(d["id"])["history"]))
    assert call("api/requests?run=" + d["run"])["total"] == 1
    act(d, actor="viewer", expected=(403,))
    act(d)
    closed(d)
    lost = one("lost-response")
    act(lost)
    final = closed(lost)
    assert final["attempts"] == 1
    assert any(row["event"] == "Receipt recovered" for row in final["history"])
    emit("PASS duplicate delivery, authorization, single decision and receipt recovery")


def checks():
    verify_service_boundary()
    call("api/requests", actor=None, expected=(403,))
    call("api/requests", actor="invented", expected=(403,))
    call("api/simulation", actor="viewer", expected=(403,))
    for scenario in ["normal", "recorded-only", "detection-failure"]:
        run = batch(scenario, 2)
        wait(lambda: len([x for x in rows(run) if x["verdict"] == "Passed"]) == 2)
        results = rows(run)
        assert {x["kind"] for x in results} == {"CheckIn", "CheckOut"}
        assert all(not x["dispatch"] and x["detections"] == 1 + (scenario == "detection-failure") for x in results)
    emit("Immediate, recorded only and detection retry passed")
    d = one("approved")
    filtered = call("api/requests?status=PendingManagerApproval&operation=Pending&search=" + d["employee"])
    assert filtered["total"] == 1 and filtered["rows"][0]["id"] == d["id"]
    assert d["movement"]["day"]["counted"] == 1 and d["movement"]["indicator"]
    assert detail(d["id"], "manager")["movement"]["indicator"] is None
    assert detail(d["id"], "viewer")["movement"] is None
    for actor in ["backup", "viewer", "admin", "south"]:
        act(d, actor, expected=(403,))
    for actor in ["backup", "south"]:
        call("api/requests/" + d["id"], actor=actor, expected=(404,))
    act(d, signal="reject", expected=(400,))
    act(d, signal="invented", expected=(400,))
    act(dict(d, revision=0), expected=(409,))
    assert any("Refused no-transition" in x["event"] for x in detail(d["id"])["history"])
    act(d)
    d = closed(d)
    assert d["deadline"] is None and d["cycle"] == 0
    decision = dict(key=d["decisionKey"], operation=d["operationId"], correlation=d["correlation"],
                    revision=d["ownerRevision"], action="Approved", actor="manager", reason=None)
    endpoint = "movements/" + d["id"] + "/decision"
    call(endpoint, decision, owner=True, expected=(404,))
    call("movements/" + d["id"], owner=True, expected=(404,))
    call("movements/" + d["id"] + "/receipt/" + d["decisionKey"], owner=True, expected=(404,))
    stop(1)
    verify_host(1, d["id"])
    start(1)
    closed(d)
    d = one("rejected")
    act(d, signal="reject", reason="private rejection reason")
    assert "private rejection reason" not in json.dumps(closed(d, "Rejected"))
    for case in ["self", "unknown"]:
        d = one(case)
        assert d["status"] == "Submitted"
        act(d, expected=(403,))
        act(d, "admin", expected=(403,))
    emit("Roles, private details, refusal, receipt replay and key conflict passed")
    for case, event in [("duplicate", "Duplicate"), ("conflict", "Conflict"), ("stale", "Obsolete"), ("manager-added", "Obsolete")]:
        d = one(case)
        wait(lambda: sum(x["event"] == event for x in detail(d["id"])["history"]) >= (2 if case == "duplicate" else 1))
        current = detail(d["id"])
        assert current["workflow"] == d["workflow"] and current["manager"] == d["manager"]
        assert call("api/requests?run=" + d["run"])["total"] == 1
        act(current, "manager" if current["manager"] else "admin")
        closed(current)
    call("simulation/hold-updates", {}, owner=True)
    try:
        early = one("manager-added", mode="automatic")
        completed = closed(early)
        assert completed["ownerRevision"] == 2 and completed["manager"] is None
        assert completed["attempts"] == 1 and not completed["late"]
        assert completed["movement"]["dispatch"][1] == {"status": "Pending", "attempts": 0}
    finally:
        sim("release")
    wait(lambda: any(x["event"] == "Obsolete" for x in detail(early["id"])["history"]))
    settled = closed(early)
    assert settled["workflow"] == completed["workflow"] and settled["message"] == completed["message"]
    assert not any(x["event"] == "Conflict" for x in settled["history"])
    emit("Early automatic review retained original assignment and exact owner revision")
    d = one("concurrency")
    assert not d["late"] and d["manager"] is None
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        results = list(pool.map(lambda actor: act(d, actor, expected=(200, 403, 409)), ["admin", "admin2"]))
    assert sum(isinstance(x, dict) for x in results) == 1
    closed(d)
    emit("Duplicate, conflict, stale update, original routing and two competing reviewers passed")
    d = one("notification-failure", 2)
    standard = one("approved", 1)
    wait(lambda: any(n["attempts"] == 2 and n["status"] == "Delivered" for n in detail(d["id"])["notices"]))
    stop(1)
    start(1)
    wait(lambda: detail(d["id"])["late"])
    late = detail(d["id"])
    assert late["version"] == 2 and late["cycle"] >= 2 and late["deadline"] is None
    assert len(set((n["recipient"], n["cycle"]) for n in late["notices"])) == len(late["notices"])
    act(late, expected=(403,))
    act(late, "admin")
    closed(late)
    standard = detail(standard["id"])
    assert not standard["deadline"] and not standard["cycle"] and standard["version"] == 1
    act(standard)
    closed(standard)
    emit("Reminders, failed notice, restart, version pin and escalation passed")
    for case in ["delay", "lost-response", "retry", "send-retry"]:
        d = one(case)
        act(d)
        if case in ("delay", "lost-response"):
            assert detail(d["id"])["operation"] == "Unconfirmed"
        if case == "lost-response":
            stop(1)
            start(1)
        final = closed(d)
        assert final["attempts"] == (2 if case == "retry" else 1)
        if case in ("delay", "lost-response"):
            assert any(row["event"] == "Receipt recovered" for row in final["history"])
        if case == "send-retry":
            assert final["movement"]["dispatch"][0]["attempts"] == 2
    emit("REST delay, lost reply with restart, precommit and transport retries passed")
    sim("hold")
    run = batch("approved")
    wait(lambda: any(x["dispatch"]["status"] == "Pending" for x in rows(run)))
    stop(0)
    start(0)
    wait(lambda: rows(run)[0]["request"])
    stop(1)
    run = batch("no-manager", owner=True)
    sent = wait(lambda: next((x for x in call("simulation", owner=True)["rows"] if x["dispatch"]["status"] == "Sent"), None))
    stop(0)
    start(1)
    # Inbox must not start a case without the independently read original.
    time.sleep(1)
    assert call("api/requests?run=" + run)["total"] == 0
    refused = subprocess.run(command(0) + ["--redeliver", completed["id"]], capture_output=True, timeout=20)
    assert refused.returncode and b"Only pending" in refused.stderr
    subprocess.run(command(0) + ["--redeliver", sent["id"]], check=True, timeout=20)
    start(0)
    wait(lambda: rows(run)[0]["request"])
    wait(lambda: any(x["event"] == "Duplicate" for x in detail(sent["id"])["history"]))
    assert call("api/requests?run=" + run)["total"] == 1
    assert detail(sent["id"])["movement"]["effects"] == 0
    emit("Intake waited for original, restored publication deduplicated, completed movement replay refused")
    sim("pause-intake")
    run = batch("approved")
    wait(lambda: rows(run))
    time.sleep(1)
    assert rows(run)[0]["request"] is None
    sim("resume-intake")
    wait(lambda: rows(run)[0]["request"])
    emit("Real process outages, pending outbox and paused intake passed")
    failed = one("failure", version=2)
    act(failed)
    d = one("approved")
    sim("offline")
    act(d)
    assert detail(d["id"])["operation"] == "WaitingRetry"
    sim("online")
    closed(d)
    wait(lambda: detail(failed["id"])["operation"] == "Failed", 75)
    locked = detail(failed["id"])
    assert locked["attempts"] == 4 and not locked["late"] and not locked["movement"]["effects"]
    retry = "api/requests/" + locked["id"] + "/retry"
    call(retry, {}, "viewer", expected=(403,))
    call(retry, {}, "manager")
    after = detail(locked["id"])
    assert after["decisionKey"] == locked["decisionKey"] and after["attempts"] == 5
    emit("Temporary outage, bounded exhaustion, reservation and retry identity passed")
    before = sim()["pending"]
    run = batch("approved", 0, "mixed", cap=before + 4, rate=8, delay=30000)
    wait(lambda: len(rows(run)) == 4)
    time.sleep(.6)
    assert len(rows(run)) == 4
    sim("pause")
    assert sim()["batch"]["state"] == "Paused"
    sim("resume")
    sim("stop")
    assert sim()["batch"]["state"] == "Stopped"
    wait(lambda: len([x for x in rows(run) if x["request"]]) == 4)
    assert {detail(row["id"])["mode"] for row in rows(run)} == {"manual", "automatic"}
    emit("Continuous, mixed, pause/resume, cap and stop passed")


def load():
    for n in [1, 10, 100, 1000]:
        start_time = time.monotonic()
        run = batch({"approved": 3, "rejected": 1, "no-manager": 2, "duplicate": 1}, n, "automatic")
        def done():
            requests = call("api/requests?run=" + run)
            assert not requests["failed"], (run, n, requests["failed"], "failed operations")
            return requests["total"] == n and requests["pending"] == 0
        wait(done, max(75, n * .6))
        elapsed = round(time.monotonic() - start_time, 3)
        results = rows(run)
        assert len(results) == len(set(x["employee"] for x in results)) == n
        assert all(x["verdict"] == "Passed" for x in results)
        emit("LOAD", n, elapsed, round(n / elapsed, 2), json.dumps(call("api/metrics")))


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("The checks require Python assertions.")
    emit("Root", LOCAL)
    try:
        init()
        KEY = (LOCAL / "peer.key").read_text()
        verify_host(0, "rollback")
        start(0)
        start(1)
        conflict = subprocess.run(command(0, port=PORT + 20), capture_output=True, timeout=20)
        assert conflict.returncode and b"lock" in conflict.stderr
        emit("PASS conflicting run refused")
        # Health checks do not exercise the review-to-attendance route. Only retry reads.
        initial = wait(sim)
        assert initial["batch"] is None and initial["total"] == 0, "Expected a fresh simulation store"
        emit("PASS simulation route and empty store")
        if "--smoke" in sys.argv:
            smoke()
        elif "--load" in sys.argv:
            load()
        else:
            checks()
        stop(1)
        stop(0)
        mismatch = subprocess.run(command(0, port=PORT + 20), capture_output=True, timeout=20)
        assert mismatch.returncode and b"original port pair" in mismatch.stderr
        init()
        start(0)
        start(1)
        assert wait(sim)["total"] > 0
        emit("PASS populated setup and restart")
        stop(1)
        verify_host(1, "revoke")
        refused = subprocess.run(command(1) + ["--setup", "true"], capture_output=True, timeout=20)
        assert refused.returncode and b"grant is disabled" in refused.stderr
        emit("PASS disabled application could not restart or re-enroll")
    finally:
        for index in list(PROCESSES):
            stop(index)
