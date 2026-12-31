"""独立 UA 服务端与一次性测试证书，不依赖 OPC Foundation .NET 的服务器和证书工具。"""
import asyncio
import datetime as dt
import ipaddress
import logging
import socket
import tempfile
from pathlib import Path

from asyncua import Server, ua
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization as enc
from cryptography.hazmat.primitives.asymmetric import rsa
from cryptography.hazmat.primitives.serialization import pkcs12


def certificate(role):
    """每个角色单独生成密钥，应用 URI 与端点身份一起写入证书。"""
    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    name = x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, role)])
    alt = [x509.UniformResourceIdentifier("urn:cross:" + role), x509.DNSName("localhost"),
           x509.DNSName(socket.gethostname()), x509.IPAddress(ipaddress.ip_address("127.0.0.1"))]
    now = dt.datetime.now(dt.timezone.utc)
    cert = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key())
            .serial_number(x509.random_serial_number()).not_valid_before(now - dt.timedelta(minutes=5))
            .not_valid_after(now + dt.timedelta(hours=1))
            .add_extension(x509.BasicConstraints(False, None), True)
            .add_extension(x509.SubjectKeyIdentifier.from_public_key(key.public_key()), False)
            .add_extension(x509.AuthorityKeyIdentifier.from_issuer_public_key(key.public_key()), False)
            .add_extension(x509.SubjectAlternativeName(alt), False)
            .add_extension(x509.KeyUsage(True, True, True, True, False, False, False, None, None), True)
            .add_extension(x509.ExtendedKeyUsage([x509.ExtendedKeyUsageOID.SERVER_AUTH,
                                                   x509.ExtendedKeyUsageOID.CLIENT_AUTH]), False)
            .sign(key, hashes.SHA256()))
    return cert, key


async def configure(server, path, port):
    """只发布签名加密端点，服务端私钥保留在内存。"""
    server.set_endpoint(f"opc.tcp://127.0.0.1:{port}/Plant")
    await server.set_application_uri("urn:cross:server")
    server.set_security_policy([ua.SecurityPolicyType.Basic256Sha256_SignAndEncrypt])
    server.set_identity_tokens([ua.AnonymousIdentityToken])
    cert, key = certificate("server")
    der = cert.public_bytes(enc.Encoding.DER)
    await server.load_certificate(der, format="der")
    await server.load_private_key(key.private_bytes(enc.Encoding.DER, enc.PrivateFormat.PKCS8, enc.NoEncryption()),
                                  format="der")
    for folder in ("trusted/certs", "own/certs", "own/private"):
        (path / folder).mkdir(parents=True)
    (path / "trusted/certs/server.der").write_bytes(der)
    cert, key = certificate("client")
    stem = "client [" + cert.fingerprint(hashes.SHA1()).hex().upper() + "]"
    (path / "own/certs" / (stem + ".der")).write_bytes(cert.public_bytes(enc.Encoding.DER))
    private = pkcs12.serialize_key_and_certificates(b"client", key, cert, None, enc.NoEncryption())
    (path / "own/private" / (stem + ".pfx")).write_bytes(private)


async def exercise(server, run, port, reference):
    """服务端确认写入后才改变独立节点，客户端必须收到该变更。"""
    index = await server.register_namespace("urn:cross:plant")
    objects = server.nodes.objects
    level = await objects.add_variable_with_id(ua.NodeId("Level", index), ua.QualifiedName("Level", index),
                                               ua.Variant(0x1234, ua.VariantType.UInt16))
    limit = await objects.add_variable_with_id(ua.NodeId("Limit", index), ua.QualifiedName("Limit", index),
                                               ua.Variant(800, ua.VariantType.UInt16))
    await limit.set_writable()
    async with server:
        task = asyncio.create_task(asyncio.to_thread(run, "Ua", port, reference))
        while not task.done():
            if await limit.read_value() == 855:
                if await level.read_value() != 0x1234:
                    raise ValueError("只读液位被修改")
                await level.write_value(0x5678, ua.VariantType.UInt16)
                break
            await asyncio.sleep(0.1)
        await task
        if await limit.read_value() != 855 or await level.read_value() != 0x5678:
            raise ValueError("OPC UA 服务端值不匹配")
        return {"Limit": 855, "Level": 0x5678, "security": "Basic256Sha256/SignAndEncrypt"}


async def test_ua(run, port, exe):
    """使用唯一目录，成功和异常路径均回收测试密钥。"""
    logging.getLogger("asyncua").setLevel(logging.WARNING)
    root = exe.parent / "OpcUaPki"
    root.mkdir(exist_ok=True)
    server = Server()
    await server.init()
    with tempfile.TemporaryDirectory(dir=root) as temp:
        path = Path(temp)
        await configure(server, path, port)
        return await exercise(server, run, port, path.name)
