# shellcheck shell=bash disable=SC2034
# Shared by the scripts in this folder. Source it, don't run it.

export RESOURCE_GROUP="${RESOURCE_GROUP:-payledger}"
deploy_app_name=payledger-deploy
repository=FotisLaz/PayLedger

# Keeps Git Bash on Windows from rewriting resource ids, which look like paths.
export MSYS_NO_PATHCONV=1

# The az CLI on Windows needs C:/..., not /tmp/....
native_path() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }

# az on Windows ends its lines with a carriage return.
azv() { az "$@" --output tsv | tr -d '\r'; }

confirm() {
  local answer
  read -r -p "$1 [y/N] " answer
  [[ "$answer" == [yY] ]]
}

require_login() {
  subscription_name=$(azv account show --query name) || { echo "Sign in first: az login"; exit 1; }
  subscription_id=$(azv account show --query id)
}
