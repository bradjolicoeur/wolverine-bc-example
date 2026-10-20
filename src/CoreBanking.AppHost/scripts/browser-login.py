#!/usr/bin/env python3
"""Disposable local authorization-code + S256 PKCE demonstration (no token logging)."""
import argparse
import base64
import hashlib
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import secrets
import urllib.error
import urllib.parse
import urllib.request
import webbrowser

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("realm", choices=["demobank", "harborcu"])
parser.add_argument("--no-open", action="store_true", help="Print the URL without opening a browser")
args = parser.parse_args()
issuer = f"http://localhost:18080/realms/{args.realm}"
redirect_uri = "http://localhost:18084/callback"
state = secrets.token_urlsafe(24)
verifier = secrets.token_urlsafe(40)
challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
completed = False


def read_json(url, form=None):
    data = urllib.parse.urlencode(form).encode() if form is not None else None
    with urllib.request.urlopen(url, data, timeout=20) as response:
        return json.load(response)


class Callback(BaseHTTPRequestHandler):
    def do_GET(self):
        global completed
        parsed = urllib.parse.urlparse(self.path)
        if parsed.path != "/callback":
            self.send_error(404)
            return
        query = urllib.parse.parse_qs(parsed.query)
        if query.get("state") != [state] or len(query.get("code", [])) != 1:
            self.send_error(400, "Invalid state or authorization response")
            return
        try:
            discovery = read_json(issuer + "/.well-known/openid-configuration")
            if discovery["issuer"] != issuer or query.get("iss") != [issuer]:
                raise ValueError("Discovery or authorization-response issuer mismatch")
            response = read_json(discovery["token_endpoint"], {
                "client_id": "core-banking-browser", "grant_type": "authorization_code",
                "redirect_uri": redirect_uri, "code": query["code"][0], "code_verifier": verifier
            })
            token = response["access_token"]
            payload = token.split(".")[1]
            claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
            if claims["iss"] != issuer:
                raise ValueError("Token issuer mismatch")
            request = urllib.request.Request("http://localhost:18081/ping", headers={"Authorization": "Bearer " + token})
            with urllib.request.urlopen(request, timeout=20) as api:
                if api.status != 200:
                    raise ValueError("API validation failed")
            message = f"Verified browser login + S256 PKCE for {args.realm}. Discovery issuer = token iss = {issuer}. Accounts /ping: 200 (API validates signature, audience and issuer). No token saved."
            completed = True
            self.send_response(200)
        except (urllib.error.URLError, ValueError, KeyError):
            message = "Login verification failed. Check local services, realm/client configuration, and retry with a fresh login. No token logged."
            self.send_response(502)
        self.send_header("Content-Type", "text/plain; charset=utf-8")
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(message.encode())
        print(message, flush=True)

    def log_message(self, *_):
        pass


url = issuer + "/protocol/openid-connect/auth?" + urllib.parse.urlencode({
    "client_id": "core-banking-browser", "response_type": "code", "scope": "openid profile email",
    "redirect_uri": redirect_uri, "state": state, "code_challenge": challenge,
    "code_challenge_method": "S256", "prompt": "login"
})
with HTTPServer(("127.0.0.1", 18084), Callback) as server:
    print("Open this local login URL:\n" + url, flush=True)
    if not args.no_open:
        webbrowser.open(url)
    while not completed:
        server.handle_request()
