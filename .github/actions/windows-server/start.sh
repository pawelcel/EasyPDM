# To be sourced by the step that uses the server: Windows runners end it together with its step.
(cd "$RUNNER_TEMP/easypdm" && exec dotnet EasyPDM.Api.dll > "$RUNNER_TEMP/server.log" 2>&1) &
curl -sSf --retry 60 --retry-delay 1 --retry-all-errors -o /dev/null http://127.0.0.1:5000/
