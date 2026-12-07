import json
import os
import sys
from urllib.parse import urlsplit

import grpc
import process_pb2
import process_pb2_grpc
import queryable_pb2
import queryable_pb2_grpc
import registry_pb2
import registry_pb2_grpc


address = urlsplit(sys.argv[1])
target = f"{address.hostname}:{address.port}"
credentials = grpc.ssl_channel_credentials(root_certificates=os.environ["KALEIDO_GRPC_CERT"].encode())
with grpc.secure_channel(target, credentials) as channel:
    process = process_pb2_grpc.KaleidoProcessStub(channel).Execute(
        process_pb2.ProcessExecuteRequestV1(
            steps=[process_pb2.ProcessStepInputV1(step_name="ReviewOrderStep", input_json=b'{"code":"PY-1"}')]
        ),
        timeout=10,
    )
    assert process.result.state == "Complete"
    assert len(process.result.steps) == 1 and process.result.steps[0].execution_status == "Completed"
    query = queryable_pb2_grpc.KaleidoQueryableStub(channel).Query(
        queryable_pb2.QueryRequestV1(source="CatalogSource"), timeout=10
    )
    assert query.total_count == 1
    assert len(query.rows) == 1 and json.loads(query.rows[0].value_json)["name"] == "one"
    catalog = registry_pb2_grpc.KaleidoLocalRegistryDiscoveryStub(channel).Discover(
        registry_pb2.RegistryReadRequest(contract_version="1.0"), timeout=10
    )
    assert len(catalog.document.services) == 1 and catalog.document.services[0].id.name == "clinic"
    assert {route.transport for route in catalog.document.routing[0].transports} == {"http", "grpc"}
    print(process.result.process_id)
