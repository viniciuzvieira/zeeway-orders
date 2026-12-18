"""Confirm that a durable charge survives an API restart during a gateway outage."""
import os
import subprocess
from uuid import UUID

from smoke import create, eventually, status_of, wait_ready


def compose(*args, mode):
    subprocess.run(["docker", "compose", *args], check=True,
                   env={**os.environ, "GATEWAY_MODE": mode})


if __name__ == "__main__":
    compose("up", "-d", "--build", mode="unavailable")
    wait_ready()
    status, order_id = create()
    assert status == 201 and status_of(order_id) == "Pending"

    def rescheduled():
        # Wait for the first failed dispatch to finish and persist its backoff.
        sql = ('SELECT count(*) FROM "Charges" WHERE "OrderId" = %s '
               'AND "Attempts" > 0 AND NOT "Completed" '
               'AND "NextAttempt" < now() + interval \'10 seconds\'')
        query = sql % ("'" + str(UUID(order_id)) + "'")
        rows = subprocess.check_output(
            ["docker", "compose", "exec", "-T", "db", "psql", "-U", "orders", "-Atc", query],
            text=True)
        return rows.strip() == "1"

    eventually(rescheduled, "Worker did not persist its retry schedule")
    compose("restart", "api", mode="unavailable")
    compose("up", "-d", "gateway", mode="recover")
    wait_ready()
    assert create() == (200, order_id)
    eventually(lambda: status_of(order_id) == "Paid", "Durable charge did not recover")
    print("Validated recovery of", order_id)
