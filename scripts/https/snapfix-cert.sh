#!/usr/bin/env bash
# SnapFix certificate tool (ADR 0016): the shop's own certificate authority (CA) and the server's HTTPS certificate. It runs
# in the tool image (Dockerfile target "backup") as the Compose service "cert", with no network.
#
#   init-ca     make the shop's CA in /ca (the removable disk that keeps it offline), never overwriting one
#   issue       make the server's certificate for SNAPFIX_HOSTNAME and SNAPFIX_LAN_IP, signed by the CA in /ca, and install it in
#               /tls with the CA's public certificate. Run again to renew
#   status      the CA's fingerprints, and the server certificate's names and expiry, from /tls (the CA is not needed)
#   signin-key  make the sign-in key certificate (ADR 0023) in /tls if there is none, never overwriting one; if there is one,
#               check that SNAPFIX_SIGNIN_KEY_PASSWORD opens it. The upgrade script runs it before anything stops
#   signin-key-replace
#               replace it (renewal, or a lost password): at the API's next start every sign-in ends once
#
# The CA's private key never leaves /ca: only its public certificate is copied to /tls. Nothing printed holds a private key
# or a password. The sign-in key certificate is not the HTTPS one and needs no CA: it only encrypts the API's sign-in keys.
# Exit codes: 0 done, 1 refused or failed, 3 (status) the certificate expires within 30 days or has expired.
set -Eeuo pipefail
umask 077
trap 'exit 130' INT TERM

readonly CA_DIR=/ca
readonly TLS_DIR=/tls
readonly CA_DAYS=1825          # five years
readonly SERVER_DAYS=397       # within every platform's limit for server certificates
readonly WARN_DAYS=30
readonly APP_UID=1654          # the API's user in its image (aspnet's APP_UID)
readonly SIGNIN_KEY=signin-keys.pfx
readonly SIGNIN_DAYS=3650      # ten years: it only encrypts keys at rest, and replacing it signs everyone out

say() { printf '%s\n' "$*" >&2; }
fail() { say "ERROR: $*"; exit 1; }

hostname_ok() { [[ "$1" =~ ^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$ ]]; }

# A private (RFC 1918) or loopback IPv4 address: SnapFix is never exposed on a public address.
lan_ip_ok() {
  local ip=$1 a b c d
  [[ "$ip" =~ ^([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})\.([0-9]{1,3})$ ]] || return 1
  a=${BASH_REMATCH[1]} b=${BASH_REMATCH[2]} c=${BASH_REMATCH[3]} d=${BASH_REMATCH[4]}
  ((a <= 255 && b <= 255 && c <= 255 && d <= 255)) || return 1
  ((a == 10)) || ((a == 172 && b >= 16 && b <= 31)) || ((a == 192 && b == 168)) || ((a == 127))
}

settings() {
  HOST=${SNAPFIX_HOSTNAME:-}
  IP=${SNAPFIX_LAN_IP:-}
  hostname_ok "$HOST" || fail "SNAPFIX_HOSTNAME must be a lower-case host name such as snapfix.home.arpa."
  lan_ip_ok "$IP" || fail "SNAPFIX_LAN_IP must be the computer's fixed private address (10.x, 172.16-31.x or 192.168.x)."
}

# The CA lives on a disk of its own, named by SNAPFIX_CA_DIR. Unset, /ca is an empty Docker volume: never a place for the CA.
require_ca_disk() {
  [[ "${SNAPFIX_CA_CONNECTED:-}" == yes && -d "$CA_DIR" && -w "$CA_DIR" ]] ||
    fail "The CA's disk is not connected. Set SNAPFIX_CA_DIR to its folder and connect it."
}

fingerprints() {
  printf 'SHA-256: %s\n' "$(openssl x509 -in "$1" -noout -fingerprint -sha256 | cut -d= -f2)"
  printf 'SHA-1:   %s\n' "$(openssl x509 -in "$1" -noout -fingerprint -sha1 | cut -d= -f2)"
}

init_ca() {
  settings
  require_ca_disk
  [[ ! -e "$CA_DIR/ca.key" && ! -e "$CA_DIR/ca.crt" ]] || fail "A CA exists already in this folder: a CA is never overwritten."
  local tmp
  tmp=$(mktemp -d "$CA_DIR/.init.XXXXXX")
  # shellcheck disable=SC2064 # the path is fixed now: $tmp is local and gone when the trap runs
  trap "rm -rf '$tmp'" EXIT
  # The name constraints ask devices to accept this CA for the shop's name and address only. Not every device enforces
  # them on a CA it was told to trust (ADR 0016): the key stays offline whatever they do.
  openssl req -x509 -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -sha256 -days "$CA_DAYS" \
    -keyout "$tmp/ca.key" -out "$tmp/ca.crt" -subj "/O=SnapFix shop/CN=SnapFix shop CA for $HOST" \
    -addext "basicConstraints=critical,CA:TRUE,pathlen:0" \
    -addext "keyUsage=critical,keyCertSign,cRLSign" \
    -addext "nameConstraints=critical,permitted;DNS:$HOST,permitted;IP:$IP/255.255.255.255" \
    -addext "subjectKeyIdentifier=hash" 2>/dev/null
  chmod 0400 "$tmp/ca.key"
  chmod 0444 "$tmp/ca.crt"
  mv "$tmp/ca.key" "$CA_DIR/ca.key"
  mv "$tmp/ca.crt" "$CA_DIR/ca.crt"
  sync "$CA_DIR"
  say "Made the shop's CA for $HOST and $IP. Its private key is $CA_DIR/ca.key: keep this disk offline and locked away."
  say "Check these on every device that is told to trust the CA:"
  fingerprints "$CA_DIR/ca.crt"
}

issue() {
  settings
  require_ca_disk
  [[ -f "$CA_DIR/ca.key" && -f "$CA_DIR/ca.crt" ]] || fail "No CA in this folder. Make one with init-ca, once."
  [[ -d "$TLS_DIR" && -w "$TLS_DIR" ]] || fail "The server's certificate folder (SNAPFIX_TLS_DIR) is not writable."
  cmp -s <(openssl x509 -in "$CA_DIR/ca.crt" -noout -pubkey) <(openssl pkey -in "$CA_DIR/ca.key" -pubout 2>/dev/null) ||
    fail "The CA's key does not belong to its certificate."
  local tmp serial
  tmp=$(mktemp -d "$TLS_DIR/.issue.XXXXXX")
  # shellcheck disable=SC2064 # as in init_ca
  trap "rm -rf '$tmp'" EXIT
  serial=$(openssl rand -hex 16)
  openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -sha256 -keyout "$tmp/server.key" -out "$tmp/server.csr" \
    -subj "/CN=$HOST" 2>/dev/null
  cat >"$tmp/server.ext" <<EOF
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature
extendedKeyUsage=serverAuth
subjectAltName=DNS:$HOST,IP:$IP
subjectKeyIdentifier=hash
authorityKeyIdentifier=keyid
EOF
  openssl x509 -req -in "$tmp/server.csr" -CA "$CA_DIR/ca.crt" -CAkey "$CA_DIR/ca.key" -set_serial "0x$serial" \
    -days "$SERVER_DAYS" -sha256 -extfile "$tmp/server.ext" -out "$tmp/server.crt" 2>/dev/null
  # Also checks the CA's name constraints: a CA made for another name or address refuses here.
  openssl verify -x509_strict -CAfile "$CA_DIR/ca.crt" "$tmp/server.crt" >/dev/null 2>"$tmp/verify.err" ||
    fail "The new certificate does not verify against the CA ($(grep -m1 -o 'lookup: .*' "$tmp/verify.err" || echo failed)). Is this the CA for $HOST and $IP?"
  cp "$CA_DIR/ca.crt" "$tmp/ca.crt"
  # The API's user reads the key; no one else does (on a Linux disk; on Windows the folder's own permissions apply).
  chown "$APP_UID:$APP_UID" "$tmp/server.key" 2>/dev/null || true
  chmod 0400 "$tmp/server.key"
  chmod 0444 "$tmp/server.crt" "$tmp/ca.crt"
  # Replaced one file at a time, the key last but one, so that a running API never reads a half-written file.
  mv "$tmp/ca.crt" "$TLS_DIR/ca.crt"
  mv "$tmp/server.key" "$TLS_DIR/server.key"
  mv "$tmp/server.crt" "$TLS_DIR/server.crt"
  sync "$TLS_DIR"
  say "Installed a certificate for $HOST and $IP, valid for $SERVER_DAYS days. Restart the API to use it:"
  say "  docker compose -f docker-compose.prod.yml --env-file .env.production up -d --force-recreate --no-deps --wait api"
}

status() {
  [[ -f "$TLS_DIR/server.crt" && -f "$TLS_DIR/ca.crt" ]] || fail "No server certificate is installed. Run issue."
  printf 'CA: %s\n' "$(openssl x509 -in "$TLS_DIR/ca.crt" -noout -subject -nameopt RFC2253 | cut -d= -f2-)"
  fingerprints "$TLS_DIR/ca.crt"
  printf 'Server certificate names: %s\n' \
    "$(openssl x509 -in "$TLS_DIR/server.crt" -noout -ext subjectAltName | tail -n +2 | tr -d ' ')"
  printf 'Server certificate expires: %s\n' "$(openssl x509 -in "$TLS_DIR/server.crt" -noout -enddate | cut -d= -f2)"
  if ! openssl x509 -in "$TLS_DIR/server.crt" -noout -checkend 0 >/dev/null; then
    say "The server certificate has EXPIRED: renew it now (README \"HTTPS on the shop's network\")."
    exit 3
  fi
  if ! openssl x509 -in "$TLS_DIR/server.crt" -noout -checkend $((WARN_DAYS * 86400)) >/dev/null; then
    say "The server certificate expires within $WARN_DAYS days: renew it."
    exit 3
  fi
}

signin_password() {
  local password=${SNAPFIX_SIGNIN_KEY_PASSWORD:-}
  ((${#password} >= 20)) || fail "SNAPFIX_SIGNIN_KEY_PASSWORD must be set in the env file, at least 20 characters (README \"Sign-in keys\")."
}

# Opens the certificate with the password and checks that it holds an RSA key. Prints nothing of either.
signin_key_opens() {
  local text
  text=$(openssl pkcs12 -in "$1" -passin env:SNAPFIX_SIGNIN_KEY_PASSWORD -nocerts -nodes 2>/dev/null |
    openssl pkey -noout -text 2>/dev/null) || return 1
  [[ "$text" == *"Private-Key: (3072 bit"* ]]
}

make_signin_key() {
  local tmp
  tmp=$(mktemp -d "$TLS_DIR/.signin.XXXXXX")
  # shellcheck disable=SC2064 # as in init_ca
  trap "rm -rf '$tmp'" EXIT
  openssl req -x509 -newkey rsa:3072 -nodes -sha256 -days "$SIGNIN_DAYS" -subj "/CN=SnapFix sign-in keys"     -addext keyUsage=critical,keyEncipherment -keyout "$tmp/key.pem" -out "$tmp/cert.pem" 2>/dev/null
  openssl pkcs12 -export -inkey "$tmp/key.pem" -in "$tmp/cert.pem" -name "SnapFix sign-in keys"     -keypbe AES-256-CBC -certpbe AES-256-CBC -macalg sha256 -passout env:SNAPFIX_SIGNIN_KEY_PASSWORD -out "$tmp/$SIGNIN_KEY"
  rm -f "$tmp/key.pem"
  signin_key_opens "$tmp/$SIGNIN_KEY" || fail "The new sign-in key certificate does not open with its password."
  # The API's user reads it; no one else does (on a Linux disk; on Windows the folder's own permissions apply).
  chown "$APP_UID:$APP_UID" "$tmp/$SIGNIN_KEY" 2>/dev/null || true
  chmod 0400 "$tmp/$SIGNIN_KEY"
  mv -f "$tmp/$SIGNIN_KEY" "$TLS_DIR/$SIGNIN_KEY"
  sync "$TLS_DIR"
}

signin_key() {
  signin_password
  [[ -d "$TLS_DIR" ]] || fail "The certificate folder (SNAPFIX_TLS_DIR) is not mounted."
  if [[ -e "$TLS_DIR/$SIGNIN_KEY" ]]; then
    signin_key_opens "$TLS_DIR/$SIGNIN_KEY" ||
      fail "The sign-in key certificate does not open with SNAPFIX_SIGNIN_KEY_PASSWORD. Restore the right password, or replace the certificate with signin-key-replace (everyone signs in again)."
    say "The sign-in key certificate is in place and opens with its password."
    return
  fi
  [[ -w "$TLS_DIR" ]] || fail "The certificate folder (SNAPFIX_TLS_DIR) is not writable."
  make_signin_key
  say "Made the sign-in key certificate. The API encrypts its sign-in keys with it from its next start."
}

signin_key_replace() {
  signin_password
  [[ -d "$TLS_DIR" && -w "$TLS_DIR" ]] || fail "The certificate folder (SNAPFIX_TLS_DIR) is not writable."
  make_signin_key
  say "Replaced the sign-in key certificate. Restart the API to use it; every sign-in then ends once:"
  say "  docker compose -f docker-compose.prod.yml --env-file .env.production up -d --force-recreate --no-deps --wait api"
}

command=${1:-}
case "$command" in
  init-ca) init_ca ;;
  issue) issue ;;
  status) status ;;
  signin-key) signin_key ;;
  signin-key-replace) signin_key_replace ;;
  *) fail "Unknown command. See the comments at the top of snapfix-cert.sh." ;;
esac
