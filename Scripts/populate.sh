#!/bin/bash

# Configuration
API_URL="http://localhost:5000/api/tokens/generate"
# Key: $ADMIN_API_KEY, else ADMIN_API_KEY from Source/Beacon/.env.
API_KEY="${ADMIN_API_KEY:-$(grep -s '^ADMIN_API_KEY=' "$(dirname "$0")/../Source/Beacon/.env" | cut -d= -f2-)}"

if ! command -v python3 > /dev/null; then
    echo "populate.sh requires python3." >&2
    exit 1
fi

AUTH_STATUS=$(curl -s -o /dev/null -w "%{http_code}" -H "X-Api-Key: $API_KEY" "http://localhost:5001/api/admin/auth/me")
case "$AUTH_STATUS" in
  200) ;;
  000) echo "Beacon is not reachable on localhost:5001. Start it with: dotnet run --project Source/Beacon"; exit 1 ;;
  *)   echo "API key rejected (HTTP $AUTH_STATUS). Set ADMIN_API_KEY or add it to Source/Beacon/.env."; exit 1 ;;
esac

ADMIN="http://localhost:5001/api/admin"
admin_call() {
    curl -s -X "$1" "$ADMIN$2" -H "X-Api-Key: $API_KEY" -H "Content-Type: application/json" ${3:+-d "$3"}
}

echo "Creating users..."
for user in "admin-dev:beacon-dev-password:admin" "analyst@melosso.example:Populate-password-2026:user" "operations@melosso.example:Populate-password-2026:admin"; do
    IFS=: read -r name password role <<< "$user"
    printf '  %s ' "$name"
    admin_call POST /users "{\"username\": \"$name\", \"password\": \"$password\", \"role\": \"$role\"}" \
        | grep -o '"role":"[a-z]*"' || echo "(exists)"
done

echo "Enabling unsubscribe surveys..."
SURVEY_SETTINGS=$(admin_call GET /settings | python3 -I -c '
import json, sys
settings = json.load(sys.stdin)
settings["enableUnsubscribeSurveys"] = True
print(json.dumps(settings))
') || exit 1
admin_call PUT /settings "$SURVEY_SETTINGS" | python3 -I -c '
import json, sys
if json.load(sys.stdin).get("enableUnsubscribeSurveys") is not True:
    sys.exit("Could not enable unsubscribe surveys.")
' || exit 1

echo "Enabling UTM tracking..."
SURVEY_SETTINGS=$(admin_call GET /settings | python3 -I -c '
import json, sys
settings = json.load(sys.stdin)
settings["enableUtmTracking"] = True
print(json.dumps(settings))
') || exit 1
admin_call PUT /settings "$SURVEY_SETTINGS" | python3 -I -c '
import json, sys
if json.load(sys.stdin).get("enableUtmTracking") is not True:
    sys.exit("Could not enable UTM tracking.")
' || exit 1

echo "Enabling database optimisations..."
SURVEY_SETTINGS=$(admin_call GET /settings | python3 -I -c '
import json, sys
settings = json.load(sys.stdin)
settings["enableOptimization"] = True
print(json.dumps(settings))
') || exit 1
admin_call PUT /settings "$SURVEY_SETTINGS" | python3 -I -c '
import json, sys
if json.load(sys.stdin).get("enableOptimization") is not True:
    sys.exit("Could not enable database optimisations.")
' || exit 1

echo "Enabling user authentication..."
SIGNIN_SETTINGS=$(admin_call GET /settings | python3 -I -c '
import json, sys
settings = json.load(sys.stdin)
settings["requireUserSignIn"] = True
print(json.dumps(settings))
') || exit 1
admin_call PUT /settings "$SIGNIN_SETTINGS" | python3 -I -c '
import json, sys
if json.load(sys.stdin).get("requireUserSignIn") is not True:
    sys.exit("Could not enable user authentication.")
' || exit 1

echo "--------------------------------------"

MIN_EMAILS_PER_BUCKET=${MIN_EMAILS:-5}
MAX_EMAILS_PER_BUCKET=${MAX_EMAILS:-300}

DOMAINS=(
  "unternehmen.eu"
  "firma.de"
  "societe.fr"
  "azienda.it"
  "empresa.es"
  "organisatie.nl"
  "bedrijf.be"
  "korporacja.pl"
  "foretag.se"
)

# Permission Universe (10 total)
PERMISSION_KEYS=(
  "Marketing"
  "Services"
  "Newsletter"
  "Alerts"
  "Promotions"
  "Compliance"
  "Analytics"
  "Third_Party_Sharing"
  "SMS_Notifications"
  "Telemarketing"
)

# Buckets
BUCKETS=(
  "marketing_campaign_dach_spring_2026"
  "marketing_campaign_nordics_sustainability_2026"
  "marketing_campaign_southern_europe_summer_2026"
  "product_update_eu_platform_q2_2026"
  "product_update_eu_platform_q3_2026"
  "mobile_app_update_eu_release"
  "cloud_service_maintenance_eu"
  "internal_engineering_berlin"
  "internal_sales_operations_paris"
  "internal_customer_support_lisbon"
  "customer_loyalty_programme_eu"
  "partner_enablement_network_eu"
  "early_access_programme_eu"
  "gdpr_mandatory_notifications_eu"
  "privacy_policy_updates_eu"
  "terms_of_service_changes_eu"
  "webinar_series_q4_2026"
  "trade_show_leads_berlin"
  "ecommerce_cart_abandonment"
  "user_research_panel"
)

# EXTRA_BUCKETS=n appends n generated buckets, e.g. to test long bucket lists.
for i in $(seq 1 "${EXTRA_BUCKETS:-0}"); do BUCKETS+=("regional_newsletter_$(printf '%03d' "$i")"); done

# Name pools keyed by TLD
get_first_names() {
    case "$1" in
        de|eu) echo "Hans Anna Lukas Emma Felix Laura Max Lena Thomas Julia" ;;
        fr)    echo "Jean Marie Pierre Sophie Thomas Emma Nicolas Julie Julien Claire" ;;
        it)    echo "Marco Giulia Luca Francesca Andrea Chiara Giovanni Elena Alessandro Sofia" ;;
        es)    echo "Carlos Laura Miguel Ana David Maria Jose Luis Antonio Sara" ;;
        nl|be) echo "Jan Sophie Lars Emma Thomas Sanne Pieter Anne Stefan Roos" ;;
        pl)    echo "Piotr Anna Krzysztof Katarzyna Tomasz Magdalena Marek Agnieszka Pawel Joanna" ;;
        se)    echo "Erik Anna Lars Emma Johan Sara Per Kristina Anders Maria" ;;
        *)     echo "Alex Jordan Morgan Casey Taylor Riley Cameron Quinn Avery Blake" ;;
    esac
}

get_last_names() {
    case "$1" in
        de|eu) echo "Muller Schmidt Weber Fischer Becker Wagner Meyer Schulz Hoffmann Koch" ;;
        fr)    echo "Dupont Martin Bernard Moreau Simon Laurent Lefebvre Leroy Roux Michel" ;;
        it)    echo "Rossi Ferrari Esposito Romano Colombo Ricci Marino Greco Bruno Conti" ;;
        es)    echo "Garcia Martinez Lopez Sanchez Perez Gonzalez Rodriguez Fernandez Diaz Torres" ;;
        nl|be) echo "Vries Bakker Janssen Visser Smit Meijer Boer Mulder Peters Dekker" ;;
        pl)    echo "Kowalski Nowak Wisniewski Wojcik Kowalczyk Kaminski Lewandowski Zielinski Szymanski Wozniak" ;;
        se)    echo "Andersson Johansson Karlsson Nilsson Eriksson Larsson Olsson Persson Svensson Gustafsson" ;;
        *)     echo "Smith Johnson Williams Brown Jones Garcia Miller Davis Wilson Moore" ;;
    esac
}

generate_name() {
    local tld="${1##*.}"
    read -ra firsts <<< "$(get_first_names "$tld")"
    read -ra lasts  <<< "$(get_last_names  "$tld")"
    echo "${firsts[$RANDOM % ${#firsts[@]}]} ${lasts[$RANDOM % ${#lasts[@]}]}"
}

# Functions
generate_email_permissions() {
    local bucket_perms=("$@")
    local total_perms=${#bucket_perms[@]}
    
    # Randomly decide how many of the available bucket permissions will be true for this user
    local true_count=$(( RANDOM % (total_perms + 1) ))

    if [[ $true_count -gt 0 ]]; then
        mapfile -t ENABLED < <(
            printf '%s\n' "${bucket_perms[@]}" \
            | shuf \
            | head -n "$true_count"
        )
    else
        ENABLED=()
    fi

    # Build JSON true/false map using only the bucket's assigned permissions
    local json=""
    for perm in "${bucket_perms[@]}"; do
        local is_enabled="false"
        for enabled_perm in "${ENABLED[@]}"; do
            if [[ "$enabled_perm" == "$perm" ]]; then
                is_enabled="true"
                break
            fi
        done
        json+="\"$perm\": $is_enabled,"
    done

    echo "${json%,}"
}


SHARED_COUNT=${SHARED_IDENTITIES:-40}
SHARED_EMAILS=()
SHARED_NAMES=()
for (( n=0; n<SHARED_COUNT; n++ )); do
    DOMAIN=${DOMAINS[$RANDOM % ${#DOMAINS[@]}]}
    NAME=$(generate_name "$DOMAIN")
    SHARED_NAMES+=("$NAME")
    SHARED_EMAILS+=("$(tr ' ' '.' <<< "${NAME,,}")$(( n + 10 ))@${DOMAIN}")
done

# Processing
echo "Initialization: Generating ${#BUCKETS[@]} buckets with $SHARED_COUNT shared identities..."

for BUCKET_NAME in "${BUCKETS[@]}"; do

    NUM_EMAILS=$(( RANDOM % (MAX_EMAILS_PER_BUCKET - MIN_EMAILS_PER_BUCKET + 1) + MIN_EMAILS_PER_BUCKET ))
    
    # Randomly select between 3 and 7 permissions from the universe for this specific bucket
    NUM_BUCKET_PERMS=$(( RANDOM % 5 + 3 ))
    mapfile -t BUCKET_PERMISSIONS < <(
        printf '%s\n' "${PERMISSION_KEYS[@]}" \
        | shuf \
        | head -n "$NUM_BUCKET_PERMS"
    )

    echo "Processing [$BUCKET_NAME]: $NUM_EMAILS users with $NUM_BUCKET_PERMS available permissions..."

    for (( i=1; i<=NUM_EMAILS; i++ )); do
        if (( SHARED_COUNT > 0 && RANDOM % 100 < ${SHARED_PERCENT:-15} )); then
            SHARED=$(( RANDOM % SHARED_COUNT ))
            EMAIL=${SHARED_EMAILS[$SHARED]}
            NAME=${SHARED_NAMES[$SHARED]}
        else
            USER_ID=$(LC_ALL=C tr -dc 'a-z0-9' < /dev/urandom | head -c 8)
            DOMAIN=${DOMAINS[$RANDOM % ${#DOMAINS[@]}]}
            EMAIL="${USER_ID}@${DOMAIN}"
            NAME=$(generate_name "$DOMAIN")
        fi

        PERMISSIONS_JSON=$(generate_email_permissions "${BUCKET_PERMISSIONS[@]}")

        PAYLOAD=$(cat <<EOF
[{
  "bucket": "$BUCKET_NAME",
  "email": "$EMAIL",
  "name": "$NAME",
  "permissions": {
    $PERMISSIONS_JSON
  }
}]
EOF
)

        RESPONSE=$(curl -s -o /dev/null -w "%{http_code}" -X POST "$API_URL" \
            -H "X-Api-Key: $API_KEY" \
            -H "Content-Type: application/json" \
            -d "$PAYLOAD")

        if [[ "$RESPONSE" -ne 200 ]]; then
            echo "Error: HTTP $RESPONSE for $EMAIL in [$BUCKET_NAME]"
        fi
    done

    echo "Finalized [$BUCKET_NAME]"
    echo "--------------------------------------"
done


# Submission Forms


ADMIN_URL="http://localhost:5001/api/admin/submissions"
SUBSCRIBE_BASE="http://localhost:5000/api/submission"

echo "Creating submission forms..."

# Create newsletter_nl form
NL_RESPONSE=$(curl -s -X POST "$ADMIN_URL" \
    -H "X-Api-Key: $API_KEY" \
    -H "Content-Type: application/json" \
    -d '{
        "name": "Dutch Newsletter",
        "bucket": "newsletter_nl",
        "permission": "Newsletter",
        "allowedOrigins": ["http://localhost:5000", "http://localhost:5001", "http://localhost:8070"],
        "language": "nl",
        "isEnabled": true,
        "disableRedirects": true,
        "collectName": true,
        "formConfig": {
            "title": "Schrijf je in voor de nieuwsbrief",
            "description": "Ontvang updates in je inbox.",
            "buttonText": "Inschrijven",
            "successMessage": "Bedankt voor je inschrijving!"
        }
    }')

NL_FORM_ID=$(echo "$NL_RESPONSE" | grep -o '"id":"[^"]*"' | head -1 | cut -d'"' -f4)
echo "Created newsletter_nl form: $NL_FORM_ID"

# Create newsletter_de form
DE_RESPONSE=$(curl -s -X POST "$ADMIN_URL" \
    -H "X-Api-Key: $API_KEY" \
    -H "Content-Type: application/json" \
    -d '{
        "name": "German Newsletter",
        "bucket": "newsletter_de",
        "permission": "Newsletter",
        "allowedOrigins": ["http://localhost:5000", "http://localhost:5001", "http://localhost:8070"],
        "language": "de",
        "isEnabled": true,
        "disableRedirects": true,
        "collectName": true,
        "formConfig": {
            "title": "Newsletter abonnieren",
            "description": "Erhalten Sie Updates direkt in Ihr Postfach.",
            "buttonText": "Abonnieren",
            "successMessage": "Vielen Dank für Ihre Anmeldung!"
        }
    }')

DE_FORM_ID=$(echo "$DE_RESPONSE" | grep -o '"id":"[^"]*"' | head -1 | cut -d'"' -f4)
echo "Created newsletter_de form: $DE_FORM_ID"

# Create newsletter_fr form
FR_RESPONSE=$(curl -s -X POST "$ADMIN_URL" \
    -H "X-Api-Key: $API_KEY" \
    -H "Content-Type: application/json" \
    -d '{
        "name": "French Newsletter",
        "bucket": "newsletter_fr",
        "permission": "Newsletter",
        "allowedOrigins": ["http://localhost:5000", "http://localhost:5001", "http://localhost:8070"],
        "language": "fr",
        "isEnabled": true,
        "disableRedirects": true,
        "collectName": true,
        "formConfig": {
            "title": "Abonnez-vous à la newsletter",
            "description": "Recevez des mises à jour dans votre boîte de réception.",
            "buttonText": "S'\''abonner",
            "successMessage": "Merci de vous être abonné !"
        }
    }')

FR_FORM_ID=$(echo "$FR_RESPONSE" | grep -o '"id":"[^"]*"' | head -1 | cut -d'"' -f4)
echo "Created newsletter_fr form: $FR_FORM_ID"

# Subscribe 2 emails to newsletter_nl
if [[ -n "$NL_FORM_ID" ]]; then
    echo "Subscribing 2 emails to newsletter_nl..."
    declare -A NL_NAMES=(["jan.devries@organisatie.nl"]="Jan de Vries" ["sophie.bakker@organisatie.nl"]="Sophie Bakker")
    for email in "jan.devries@organisatie.nl" "sophie.bakker@organisatie.nl"; do
        curl -s -o /dev/null -w "  %{http_code} $email\n" -X POST "$SUBSCRIBE_BASE/$NL_FORM_ID/subscribe" \
            -H "Content-Type: application/json" \
            -H "Origin: http://localhost:8070" \
            -d "{\"email\": \"$email\", \"name\": \"${NL_NAMES[$email]}\", \"consent\": \"true\"}"
    done
fi

# Subscribe 3 emails to newsletter_de
if [[ -n "$DE_FORM_ID" ]]; then
    echo "Subscribing 3 emails to newsletter_de..."
    declare -A DE_NAMES=(["hans.mueller@firma.de"]="Hans Muller" ["anna.schmidt@firma.de"]="Anna Schmidt" ["lukas.weber@unternehmen.eu"]="Lukas Weber")
    for email in "hans.mueller@firma.de" "anna.schmidt@firma.de" "lukas.weber@unternehmen.eu"; do
        curl -s -o /dev/null -w "  %{http_code} $email\n" -X POST "$SUBSCRIBE_BASE/$DE_FORM_ID/subscribe" \
            -H "Content-Type: application/json" \
            -H "Origin: http://localhost:8070" \
            -d "{\"email\": \"$email\", \"name\": \"${DE_NAMES[$email]}\", \"consent\": \"true\"}"
    done
fi

# Subscribe 2 emails to newsletter_fr
if [[ -n "$FR_FORM_ID" ]]; then
    echo "Subscribing 2 emails to newsletter_fr..."
    declare -A FR_NAMES=(["jean.dupont@societe.fr"]="Jean Dupont" ["marie.curie@societe.fr"]="Marie Curie")
    for email in "jean.dupont@societe.fr" "marie.curie@societe.fr"; do
        curl -s -o /dev/null -w "  %{http_code} $email\n" -X POST "$SUBSCRIBE_BASE/$FR_FORM_ID/subscribe" \
            -H "Content-Type: application/json" \
            -H "Origin: http://localhost:8070" \
            -d "{\"email\": \"$email\", \"name\": \"${FR_NAMES[$email]}\", \"consent\": \"true\"}"
    done
fi

echo "--------------------------------------"
# v1.9.0 examples

echo "Creating the Melosso brand identity..."
MELOSSO_ID=$(admin_call GET /brand-identities | grep -o '"id":[0-9]*,"name":"Melosso"' | head -1 | grep -o '[0-9]\+' | head -1)
[[ -z "$MELOSSO_ID" ]] && MELOSSO_ID=$(admin_call POST /brand-identities '{"name": "Melosso"}' | grep -o '"id":[0-9]*' | head -1 | cut -d: -f2)
if [[ -n "$MELOSSO_ID" ]]; then
    admin_call PUT "/brand-identities/$MELOSSO_ID" '{
        "name": "Melosso",
        "settings": {
            "primaryAccent": "#059669",
            "surfaceColour": "#F8FAFC",
            "theme": "system",
            "browserTitle": "Marketing preferences",
            "pageTitle": "Your marketing preferences",
            "pageBody": "Choose which updates you receive from Melosso.",
            "emailTitle": "Confirm your subscription",
            "emailBody": "Confirm your email address to start receiving updates from Melosso.",
            "confirmTitle": "Subscription confirmed",
            "confirmMsg": "Thanks. Your preferences are saved.",
            "footer": "This link is intented for the following recipient:"
        }
    }' > /dev/null
    admin_call PUT "/brand-identities/$MELOSSO_ID/buckets" \
        '{"buckets": ["customer_loyalty_programme_eu", "partner_enablement_network_eu", "early_access_programme_eu"]}' > /dev/null
    echo "  Melosso identity $MELOSSO_ID on 3 buckets"
fi

echo "Creating webhooks..."
admin_call POST /buckets/customer_loyalty_programme_eu/webhook \
    '{"url": "https://httpbin.org/post", "method": "POST"}' > /dev/null && echo "  customer_loyalty_programme_eu: enabled"
admin_call POST /buckets/partner_enablement_network_eu/webhook \
    '{"url": "https://httpbin.org/post", "method": "POST", "headers": {"X-Source": "beacon"}}' > /dev/null
admin_call PUT /buckets/partner_enablement_network_eu/webhook/enabled '{"enabled": false}' > /dev/null && echo "  partner_enablement_network_eu: disabled"

echo "Adding the OIDC stub as a sign-in provider..."
if curl -s -o /dev/null --max-time 2 http://127.0.0.1:9555/.well-known/openid-configuration; then
    RESULT=$(admin_call POST /oidc/providers '{"slug": "dev-stub", "name": "Dev stub", "authority": "http://127.0.0.1:9555", "clientId": "beacon", "clientSecret": "beacon-dev-secret", "isEnabled": true, "createAccounts": true, "createdRole": "user"}')
    case "$RESULT" in
        *'"id"'*) echo "  dev-stub added" ;;
        *"already in use"*) echo "  dev-stub exists" ;;
        *) echo "  skipped: $RESULT" ;;
    esac
else
    echo "  skipped: start the stub with  dotnet run Scripts/oidc-stub.cs  and run Beacon with ALLOW_PRIVATE_NETWORK=true"
fi

echo "Pointing object storage at the S3 stub..."
if curl -s -o /dev/null --max-time 2 "http://127.0.0.1:9556/beacon?location"; then
    SETTINGS=$(admin_call GET /settings | python3 -I -c '
import json, sys
c = json.load(sys.stdin)
c.update(objectStorage=True, objectStorageProvider="minio", objectStorageBucket="beacon", objectStorageRegion="us-east-1",
         objectStorageEndpoint="http://127.0.0.1:9556", objectStorageAccessKey="beacon-dev",
         objectStorageSecretKey="beacon-dev-secret", objectStoragePublicUrl="http://127.0.0.1:9556/beacon")
print(json.dumps(c))')
    RESULT=$(admin_call PUT /settings "$SETTINGS")
    case "$RESULT" in
        *'"objectStorage":true'*) echo "  object storage set (restart Beacon if it ran with local storage)" ;;
        *) echo "  skipped: $RESULT" ;;
    esac
else
    echo "  skipped: start the stub with  dotnet run Scripts/s3-stub.cs"
fi

echo "Renaming and erasing a subscriber..."
identity_hash() {
    admin_call GET "/identities?page=1&pageSize=1&search=$1&searchType=email" | grep -o '"emailHash":"[a-f0-9]*"' | head -1 | cut -d'"' -f4
}
RENAME_HASH=$(identity_hash "jan.devries@organisatie.nl")
[[ -n "$RENAME_HASH" ]] && admin_call PUT "/identities/$RENAME_HASH/name" '{"name": "Jan de Vries-Bakker"}' > /dev/null && echo "  renamed jan.devries@organisatie.nl"
ERASE_HASH=$(identity_hash "marie.curie@societe.fr")
[[ -n "$ERASE_HASH" ]] && admin_call DELETE "/identities/$ERASE_HASH" > /dev/null && echo "  erased marie.curie@societe.fr (see Audit, source Erasure)"

echo "Backdating records for the data policies..."
ENV_FILE="$(dirname "$0")/../Source/Beacon/.env"
DB_PROVIDER="${DATABASE_PROVIDER:-$(grep -s '^DATABASE_PROVIDER=' "$ENV_FILE" | cut -d= -f2-)}"
DB_SOURCE="${CONNECTION_STRING:-$(grep -s '^CONNECTION_STRING=' "$ENV_FILE" | cut -d= -f2-)}"
DB_SOURCE="${DB_SOURCE:-Data Source=Beacon.db}"
DB_FILE=$(sed -n 's/.*Data Source=\([^;]*\).*/\1/Ip' <<< "$DB_SOURCE")
[[ -n "$DB_FILE" && "$DB_FILE" != /* ]] && DB_FILE="$(dirname "$0")/../Source/Beacon/$DB_FILE"
if [[ "${DB_PROVIDER:-sqlite}" != "sqlite" ]] || ! command -v python3 > /dev/null || [[ ! -f "$DB_FILE" ]]; then
    echo "  skipped: needs python3 and the SQLite database file (${DB_FILE:-not found})"
else
    python3 -I - "$DB_FILE" <<'EOF'
import random, sqlite3, sys
db = sqlite3.connect(sys.argv[1], timeout=30)
rng = random.Random(190)

def shift(rows, days, base="ChangedAt"):
    stamp = f"strftime('%Y-%m-%d %H:%M:%f', {base}, ?)"
    for rid, bucket, email_hash, permission in rows:
        delta = f"-{days()} days"
        db.execute(f"update ConsentRecords set ChangedAt = {stamp} where Id = ?", (delta, rid))
        db.execute(f"update ConsentAuditEntries set ChangedAt = {stamp} where Bucket = ? and EmailHash = ? and Permission = ?",
                   (delta, bucket, email_hash, permission))
    return len(rows)

def pick(where, limit):
    return db.execute(f"select Id, Bucket, EmailHash, Permission from ConsentRecords where {where} order by random() limit {limit}").fetchall()

spread = shift(pick("ChangedAt > datetime('now', '-1 day')", -1), lambda: rng.randint(0, 179))
stale_optout = 0
if not db.execute("select 1 from ConsentRecords where Status = 1 and ChangedAt < datetime('now', '-1095 days')").fetchone():
    stale_optout = shift(pick("Status = 1 and EncryptedEmail is not null", 40), lambda: rng.randint(1100, 1500))
pending_old = pending_new = 0
if not db.execute("select 1 from ConsentRecords where Status = 2").fetchone():
    old, new = pick("Status = 0", 30), pick("Status = 0", 12)
    new = [r for r in new if r not in old]
    for rid, *_ in old + new:
        db.execute("update ConsentRecords set Status = 2 where Id = ?", (rid,))
    pending_old = shift(old, lambda: rng.randint(31, 70), base="'now'")
    pending_new = shift(new, lambda: rng.randint(1, 20), base="'now'")
db.commit()
print(f"  {spread} records spread over 180 days")
print(f"  {stale_optout} opted-out records older than 3 years (retention purge)")
print(f"  {pending_old} pending confirmations older than 30 days (pending confirmation purge), {pending_new} recent")
EOF
    admin_call DELETE /cache > /dev/null
    admin_call POST /data-policies/run > /dev/null
    sleep 3
    PENDING_TASK=$(admin_call GET "/data-policies/tasks?limit=20" | python3 -I -c '
import json, sys
tasks = json.load(sys.stdin)
print(next((t["id"] for t in tasks if t["taskType"] in ("PendingConfirmationPurge", 1) and t["status"] in ("PendingApproval", 0)), ""))')
    if [[ -n "$PENDING_TASK" ]]; then
        admin_call POST "/data-policies/tasks/$PENDING_TASK/approve" > /dev/null
        echo "  pending confirmation purge approved; retention purge awaits approval under Workflow"
    else
        echo "  no policy task queued (see Workflow)"
    fi
fi

# POPULATE_SURVEYS=0 skips survey reasons and sample answers.
if [[ "${POPULATE_SURVEYS:-1}" == "1" ]]; then
    echo "Configuring unsubscribe surveys..."
    BEACON_POPULATE_KEY="$API_KEY" python3 -I - "$API_URL" "$ADMIN" <<'EOF' || exit 1
import json
import os
import random
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid
from concurrent.futures import ThreadPoolExecutor
from html.parser import HTMLParser
from http.cookiejar import CookieJar


class FormInputs(HTMLParser):
    def __init__(self, html):
        super().__init__()
        self.fields = {}
        self.checkboxes = []
        self.feed(html)

    def handle_starttag(self, tag, attrs):
        attributes = dict(attrs)
        if tag != "input" or "name" not in attributes:
            return
        if attributes.get("type") == "hidden":
            self.fields[attributes["name"]] = attributes.get("value", "")
        elif attributes.get("type") == "checkbox" and attributes["name"].startswith("pref_"):
            self.checkboxes.append(attributes["name"])


api_url, admin_url = sys.argv[1:]
origin = urllib.parse.urlsplit(api_url)
public_url = f"{origin.scheme}://{origin.netloc}"
key = os.environ["BEACON_POPULATE_KEY"]
admin = urllib.request.build_opener()


def request(client, url, method="GET", body=None, admin=False):
    headers = {"X-Api-Key": key} if admin else {}
    if body is not None:
        content_type = "application/json" if admin else "application/x-www-form-urlencoded"
        headers["Content-Type"] = content_type
        body = (json.dumps(body) if admin else urllib.parse.urlencode(body)).encode()
    with client.open(urllib.request.Request(url, body, headers, method=method), timeout=30) as result:
        return result.read().decode()


MARKETING = ["Too many emails", "Content is not relevant to me", "I never signed up", "I prefer another channel", "Other"]
PRODUCT = ["I no longer use the product", "Updates are too frequent", "Content is too technical", "Other"]
EVENTS = ["I can't attend", "Topics don't interest me", "Too many invitations", "Other"]
SURVEYS = {
    "marketing_campaign_dach_spring_2026": MARKETING,
    "marketing_campaign_nordics_sustainability_2026": MARKETING,
    "marketing_campaign_southern_europe_summer_2026": MARKETING,
    "product_update_eu_platform_q2_2026": PRODUCT,
    "product_update_eu_platform_q3_2026": PRODUCT,
    "mobile_app_update_eu_release": PRODUCT,
    "cloud_service_maintenance_eu": ["I don't use this service anymore", "Notices are too frequent", "I never signed up"],
    "customer_loyalty_programme_eu": ["Rewards are not worth it", "Too many emails", "I left the programme", "Other"],
    "partner_enablement_network_eu": ["No longer a partner", "Content is not relevant to me", "Other"],
    "early_access_programme_eu": ["Too many test builds", "No time to give feedback", "Other"],
    "webinar_series_q4_2026": EVENTS,
    "trade_show_leads_berlin": ["I never signed up", "I only wanted the brochure", "Too many follow-ups"],
    "ecommerce_cart_abandonment": ["I already bought it", "Reminders feel pushy", "I changed my mind", "Other"],
    "newsletter_nl": ["Te veel e-mails", "Niet meer relevant", "Nooit aangemeld", "Anders"],
    "newsletter_de": ["Zu viele E-Mails", "Inhalte nicht relevant", "Nie angemeldet", "Sonstiges"],
    "newsletter_fr": ["Trop d'e-mails", "Contenu non pertinent", "Jamais inscrit", "Autre"],
    # One reason: the bucket shows the "too few reasons" state.
    "user_research_panel": ["No time for research sessions"],
}
LANGUAGES = {"newsletter_nl": "nl", "newsletter_de": "de", "newsletter_fr": "fr"}


def configure(bucket, labels):
    url = f"{admin_url}/buckets/{bucket}/options"
    settings = json.loads(request(admin, url, admin=True))
    existing = [{"id": r["id"], "label": r["label"]} for r in settings["surveyReasons"]]
    request(admin, url, "PUT", {
        "doubleOptIn": settings["doubleOptIn"], "utmCampaign": settings["utmCampaign"],
        "surveyReasons": existing or [{"label": label} for label in labels]
    }, admin=True)
    return json.loads(request(admin, url, admin=True))


def respond(bucket, permissions, reasons, rng):
    browser = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(CookieJar()))
    generated = json.loads(request(admin, api_url, "POST", [{
        "bucket": bucket, "email": f"survey-{uuid.uuid4().hex[:12]}@example.invalid",
        "permissions": {permission: True for permission in permissions},
        "skipConfirmationEmail": True, "language": LANGUAGES.get(bucket, "en")
    }], admin=True))
    url = public_url + "/u/" + generated["tokens"][0]["token"]
    form = FormInputs(request(browser, url))
    body = {"__RequestVerificationToken": form.fields["__RequestVerificationToken"]}
    if len(form.checkboxes) > 1 and rng.random() < 0.6:
        dropped = rng.choice(form.checkboxes)
        body |= {"action": "update"} | {name: "on" for name in form.checkboxes if name != dropped}
    else:
        body["action"] = "unsubscribe_all"
    survey = FormInputs(request(browser, url, "POST", body)).fields
    if "survey" not in survey:
        raise ValueError(f"no survey offered for {bucket}")
    if rng.random() >= 0.75:
        return None
    reason = rng.choices(reasons, weights=range(len(reasons), 0, -1))[0]
    request(browser, url, "POST", {
        "__RequestVerificationToken": survey["__RequestVerificationToken"],
        "action": "feedback", "survey": survey["survey"], "reason": reason
    })
    return reason


def populate(bucket, labels):
    details = json.loads(request(admin, f"{admin_url}/buckets/{bucket}", admin=True))
    options = configure(bucket, labels)
    blocker = options["surveyBlocker"] or ("archived" if details["isArchived"] else None) or (None if details["permissions"] else "no permissions")
    if blocker:
        return bucket, 0, 0, blocker
    reasons = [r["id"] for r in options["surveyReasons"]]
    before = {r["id"]: r["responses"] for r in options["surveyReasons"]}
    rng = random.Random(bucket)
    answers = [respond(bucket, details["permissions"], reasons, rng) for _ in range(rng.randint(4, 10))]
    after = {r["id"]: r["responses"] for r in json.loads(request(admin, f"{admin_url}/buckets/{bucket}/options", admin=True))["surveyReasons"]}
    expected = {reason: before[reason] + answers.count(reason) for reason in reasons}
    if after != expected:
        raise ValueError(f"reason counts for {bucket}: {after} != {expected}")
    return bucket, len(answers), sum(answer is not None for answer in answers), None


try:
    with ThreadPoolExecutor(4) as pool:
        results = list(pool.map(lambda item: populate(*item), SURVEYS.items()))
except urllib.error.HTTPError as error:
    sys.exit(f"  Survey population failed: HTTP {error.code} {error.url}")
except (urllib.error.URLError, TimeoutError, ValueError, KeyError, TypeError) as error:
    sys.exit(f"  Survey population failed: {error}")
for bucket, offered, answered, blocker in results:
    print(f"  [{bucket}] " + (f"survey inactive ({blocker})" if blocker else f"{answered}/{offered} surveys answered"))
EOF
fi

echo "Suppressing and one-click unsubscribing..."
# The first shared identity checks as opted out in every bucket: Subscribers shows the Suppressed badge.
curl -s -o /dev/null -w "  suppressions %{http_code}\n" -X POST "http://localhost:5000/api/suppressions" \
    -H "X-Api-Key: $API_KEY" -H "Content-Type: application/json" \
    -d "{\"items\": [{\"email\": \"${SHARED_EMAILS[0]}\", \"suppressed\": true}, {\"email\": \"complaint@melosso.example\", \"suppressed\": true}], \"notify\": false}"
# A one-click opt-out adds a One-click entry to Audit.
ONE_CLICK_TOKEN=$(curl -s -X POST "$API_URL" -H "X-Api-Key: $API_KEY" -H "Content-Type: application/json" \
    -d "[{\"bucket\": \"${BUCKETS[0]}\", \"email\": \"one-click@melosso.example\", \"permissions\": {\"${PERMISSION_KEYS[0]}\": true}, \"skipConfirmationEmail\": true}]" \
    | python3 -I -c 'import json, sys; print(json.load(sys.stdin)["tokens"][0]["token"])')
curl -s -o /dev/null -w "  one-click %{http_code}\n" -X POST "http://localhost:5000/u/$ONE_CLICK_TOKEN/one-click" \
    -d "List-Unsubscribe=One-Click"

echo "Archiving and deleting a bucket..."
# Each bucket change adds a Configuration entry to Audit. The deleted bucket keeps its consent history there.
for bucket in archived_campaign_2025 deleted_test_bucket; do
    curl -s -o /dev/null -X POST "$API_URL" -H "X-Api-Key: $API_KEY" -H "Content-Type: application/json" \
        -d "[{\"bucket\": \"$bucket\", \"email\": \"retired@melosso.example\", \"permissions\": {\"newsletter\": false}, \"skipConfirmationEmail\": true}]"
done
admin_call POST /buckets/archived_campaign_2025/archive > /dev/null && echo "  archived archived_campaign_2025"
admin_call DELETE /buckets/deleted_test_bucket > /dev/null && echo "  deleted deleted_test_bucket"

echo "--------------------------------------"
echo "Operation complete."
