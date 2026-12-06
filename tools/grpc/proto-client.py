import json
import os
import sys
from urllib.parse import urlsplit

import grpc
import kaleido_pb2
import kaleido_pb2_grpc
import queryable_pb2
import queryable_pb2_grpc


address = urlsplit(sys.argv[1])
target = f"{address.hostname}:{address.port}"
credentials = grpc.ssl_channel_credentials(root_certificates=os.environ["KALEIDO_GRPC_CERT"].encode())
with grpc.secure_channel(target, credentials) as channel:
    process = kaleido_pb2_grpc.KaleidoProcessStub(channel).Execute(
        kaleido_pb2.ProcessExecuteRequest(
            steps=[kaleido_pb2.ProcessStepInput(step_name="ReviewOrderStep", input_json=b'{"code":"PY-1"}')]
        ),
        timeout=10,
    )
    assert process.state == "Complete"
    assert len(process.steps) == 1 and process.steps[0].status == "Completed"
    query = queryable_pb2_grpc.KaleidoQueryableStub(channel).Query(
        queryable_pb2.QueryRequestV1(source="CatalogSource"), timeout=10
    )
    assert query.total_count == 1
    assert len(query.rows) == 1 and json.loads(query.rows[0].value_json)["name"] == "one"
    print(process.process_id)
