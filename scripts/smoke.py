"""Exercise the running stack with the Python standard library."""
import json
import os
import time
import uuid
from urllib.request import Request, urlopen
from urllib.error import URLError

base = "http://127.0.0.1:" + os.getenv("ORDERS_PORT", "8080")
key = str(uuid.uuid4())
payload = json.dumps({"customerEmail": "demo@example.test", "total": 39.8,
                      "items": [{"sku": "COFFEE", "quantity": 2, "unitPrice": 19.9}]}).encode()


def eventually(check, message):
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline:
        try:
            if result := check():
                return result
        except (URLError, ConnectionError, TimeoutError):
            pass
        time.sleep(1)
    raise RuntimeError(message)


def create():
    req = Request(base + "/orders", data=payload, headers={
        "Content-Type": "application/json", "Idempotency-Key": key, "X-Correlation-ID": key})
    with urlopen(req, timeout=5) as response:
        assert response.headers["X-Correlation-ID"] == key
        return response.status, json.load(response)["id"]


def status_of(order_id):
    with urlopen(base + "/orders/" + order_id, timeout=5) as response:
        return json.load(response)["status"]


def wait_ready():
    eventually(lambda: urlopen(base + "/health/ready", timeout=3).read() == b"Healthy",
               "API did not become ready")


if __name__ == "__main__":
    wait_ready()
    status, order_id = create()
    assert status == 201
    assert create() == (200, order_id)
    eventually(lambda: status_of(order_id) == "Paid", "Payment did not reach Paid")
    print(order_id)
