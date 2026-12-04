# Copy Git-visible working files into a disposable build tree. Tracked paths can
# still be listed by Git after a working-tree deletion, so check them on disk.
stage_working_tree() {
    local repo=$1 destination=$2 path
    shift 2
    mkdir -p "$destination"
    (
        cd "$repo"
        git ls-files -z --cached --others --exclude-standard --deduplicate -- "$@" |
            while IFS= read -r -d '' path; do
                case "/$path/" in
                    */.git/*|*/node_modules/*|*/bin/*|*/obj/*|*/TestResults/*|*/test-results/*|*/playwright-report/*) continue ;;
                esac
                if [[ -f $path || -L $path ]]; then
                    printf '%s\0' "$path"
                fi
            done | tar -cf - --null --no-recursion -T -
    ) | tar -xC "$destination"
}
