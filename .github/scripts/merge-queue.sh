#!/usr/bin/env bash
# The merge queue (update-prs.yml runs this in a full checkout of master). See that file for when it runs and why.
#
# A train: every waiting pull request that merges cleanly is merged into one branch, train/<master's sha>, and CI
# runs once on it, while the riders' own runs are stopped. If that passes, the pull requests are squash-merged in the same order, which gives master exactly
# the tree CI tested. So seven waiting pull requests cost one CI run, not seven, and a merge no longer restarts the
# runs of the others.
#
# Order: the pull requests that share the fewest changed files with the others board first, then the oldest. One
# that doesn't merge cleanly onto the train is left for the next train (after the ones it clashes with have landed,
# its branch needs master merged in). A pull request whose own CI failed doesn't board.
#
# When a train's CI fails, the queue goes one at a time until master moves: the oldest pull request is brought up to
# date and its own CI decides, so the one that broke the train shows itself and stays out of the next.
#
# Needs GH_REPO, SHA, READ_TOKEN, WRITE_TOKEN, HAS_QUEUE_TOKEN and GITHUB_EVENT_NAME; RUNNER_TEMP for notes.
set -u

# api read|write ARGS...: gh api with the read or write token. Prints the response; returns gh's status.
# Server errors and secondary limits are tried again with a wait. A spent hourly limit returns 75 when the
# reset is more than two minutes off (waiting longer would only hold the runner), after waiting otherwise.
api() {
  local token=$READ_TOKEN out err status attempt reset wait
  [ "$1" = write ] && token=$WRITE_TOKEN
  shift
  for attempt in 1 2 3 4; do
    err=$(mktemp)
    out=$(GH_TOKEN=$token gh api "$@" 2>"$err"); status=$?
    if [ $status -eq 0 ]; then rm -f "$err"; [ -n "$out" ] && printf '%s\n' "$out"; return 0; fi
    if grep -q 'API rate limit exceeded' "$err"; then
      reset=$(GH_TOKEN=$token gh api rate_limit --jq '.resources.core.reset' 2>/dev/null)
      [[ "$reset" =~ ^[0-9]+$ ]] || reset=0
      wait=$(( reset - $(date +%s) + 5 ))
      if [ "$reset" -eq 0 ] || [ $wait -gt 120 ]; then
        echo "$reset" > "$RUNNER_TEMP/rate-limit-reset"
        rm -f "$err"; return 75
      fi
      [ $wait -gt 0 ] && sleep $wait
    elif grep -Eq 'secondary rate limit|HTTP 429|HTTP 5[0-9][0-9]|timeout|connection reset' "$err"; then
      sleep $(( attempt * 20 ))
    else
      cat "$err" >&2; rm -f "$err"; return $status
    fi
    rm -f "$err"
  done
  echo "gh api $* still failing after 4 tries" >&2
  return 75
}

# Ends the run without failing it: the API is out of reach for now, and nothing here is broken.
busy() {
  local reset when=""
  reset=$(cat "$RUNNER_TEMP/rate-limit-reset" 2>/dev/null || echo 0)
  [ "$reset" -gt 0 ] && when=" until $(date -u -d "@$reset" +%H:%M) UTC"
  echo "::warning::The GitHub API is busy or rate limited$when, so $1 waits. The next merge, failed CI run or a manual run of this workflow carries on."
  exit 0
}

# say SHA STATE TEXT [TRAIN]: the "Merge train" line in a pull request's checks, so the train shows where the pull
# request is read. STATE is pending, success or failure; with TRAIN the line links to that train's CI runs.
say() {
  local url="https://github.com/$GH_REPO/actions/workflows/update-prs.yml"
  [ -n "${4:-}" ] && url="https://github.com/$GH_REPO/actions/workflows/ci.yml?query=branch%3A${4//\//%2F}"
  api read -X POST "repos/$GH_REPO/statuses/$1" -f context="Merge train" -f state="$2" \
    -f description="${3:0:140}" -f target_url="$url" --silent 2>/dev/null || true
}
# The riders of a train, as "number sha" lines in boarding order.
riders_of() {
  git log --reverse --merges --first-parent --format=%s "origin/master..$1" | sed -n 's/^Train: #\([0-9]*\) \([0-9a-f]*\)$/\1 \2/p'
}

# A stacked pull request targets the branch of the pull request below it. Once that one has merged, point
# the stacked one at master. (GitHub does this itself only when it deletes the merged branch.)
if [ "$GITHUB_EVENT_NAME" = push ]; then
  merged_refs=$(api read "repos/$GH_REPO/commits/$SHA/pulls" --jq '.[] | select(.merged_at != null) | .head.ref') ||
    { [ $? -eq 75 ] && busy "retargeting stacked pull requests"; echo "::warning::Couldn't look up the merged pull request; stacked ones weren't retargeted"; merged_refs=""; }
  for merged in $merged_refs; do
    stacked=$(api read "repos/$GH_REPO/pulls?state=open&base=$merged&per_page=100" --jq '.[].number') ||
      { [ $? -eq 75 ] && busy "retargeting the pull requests stacked on $merged"; continue; }
    for number in $stacked; do
      if api write -X PATCH "repos/$GH_REPO/pulls/$number" -f base=master --silent; then
        echo "#$number was stacked on $merged; it now targets master"
      else
        [ $? -eq 75 ] && busy "retargeting #$number onto master"
        echo "::warning::#$number is stacked on $merged and couldn't be retargeted; point it at master by hand"
      fi
    done
  done
fi

if [ "$HAS_QUEUE_TOKEN" != "true" ]; then
  echo "::notice::No QUEUE_TOKEN secret, so no pull request is updated (see the note at the top of this file)"
  exit 0
fi

# Open, ready pull requests into master from this repository with auto-merge on, oldest first.
list_queue() {
  api read "repos/$GH_REPO/pulls?state=open&base=master&sort=created&direction=asc&per_page=100" \
    --jq '.[] | select(.draft | not) | select(.auto_merge != null)
              | select(.head.repo.full_name == "'"$GH_REPO"'") | "\(.number) \(.head.sha)"'
}

# ci_of SHA|BRANCH KIND: none, running, or the conclusion of the newest CI run for a commit or a branch.
ci_of() {
  local query="head_sha=$1"
  [ "${2:-}" = branch ] && query="branch=$1&event=workflow_dispatch"
  api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?$query&per_page=1" \
    --jq '.workflow_runs[0] | if . == null then "none" elif .status != "completed" then "running" else .conclusion end'
}

# One at a time: the oldest pull request is brought up to date, its own CI runs and auto-merge takes it.
single() {
  local queue number sha behind ci
  queue=$1
  while read -r number sha; do
    behind=$(api read "repos/$GH_REPO/compare/master...$sha" --jq '.behind_by') ||
      { [ $? -eq 75 ] && busy "#$number"; echo "::warning::Couldn't compare #$number with master; skipping it"; continue; }
    if [ "$behind" = "0" ]; then
      # Up to date already: it's at the front unless its CI failed, in which case the next one goes.
      ci=$(api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?head_sha=$sha&per_page=1" \
        --jq '.workflow_runs[0] | if . == null then "none" elif .status != "completed" then "running" else .conclusion end') ||
        { [ $? -eq 75 ] && busy "#$number"; ci=unknown; }
      case "$ci" in
        cancelled)
          # Most likely stopped when it boarded a train that then failed: run it again and let it decide.
          run=$(api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?head_sha=$sha&per_page=1" --jq '.workflow_runs[0].id')
          if [ -n "$run" ] && api write -X POST "repos/$GH_REPO/actions/runs/$run/rerun" --silent; then
            echo "#$number is up to date and its cancelled CI was started again"; return 0
          fi
          echo "#$number is up to date but its CI was cancelled and couldn't be started again; skipping it"; continue ;;
        failure|timed_out|action_required) echo "#$number is up to date but its CI is $ci; skipping it"; continue ;;
        *) echo "#$number is up to date and its CI is $ci" ;;
      esac
      return 0
    fi

    # The update is an ordinary push made with the token, so the pull request's own CI runs on it.
    if api write -X PUT "repos/$GH_REPO/pulls/$number/update-branch" -f expected_head_sha="$sha" --silent; then
      echo "#$number is being brought up to date; its CI runs on the new commit"
      return 0
    else
      [ $? -eq 75 ] && busy "updating #$number"
    fi
    echo "::warning::#$number couldn't be updated (a merge conflict, or a new push); it needs updating by hand"
  done <<< "$queue"
}

queue=$(list_queue) ||
  { [ $? -eq 75 ] && busy "the queue"; echo "::error::Couldn't list the open pull requests"; exit 1; }

git fetch --quiet origin master '+refs/heads/train/*:refs/remotes/origin/train/*' --prune
master=$(git rev-parse origin/master)
train="train/${master:0:12}"
remote() { git -c "http.https://github.com/.extraheader=" push --quiet "https://x-access-token:${WRITE_TOKEN}@github.com/${GH_REPO}.git" "$@"; }

# Trains built on an older master tested a tree master no longer leads to.
for stale in $(git for-each-ref --format='%(refname:lstrip=3)' refs/remotes/origin/train/); do
  [ "$stale" = "$train" ] && continue
  for run in $(api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?branch=$stale&per_page=20" \
      --jq '.workflow_runs[] | select(.status != "completed") | .id'); do
    api write -X POST "repos/$GH_REPO/actions/runs/$run/cancel" --silent
  done
  remote --delete "$stale" 2>/dev/null && echo "Removed the stale $stale and stopped its CI"
done

# The train's run now decides, so the own runs of every pull request in the queue stop. A rider's run would only hold
# the runners the train is waiting for. One left off the train boards the next: if its own run went green first it
# would merge by itself, master would move and the train in flight would be scrapped. (A cancelled run doesn't keep a
# pull request off a train; a failed one does, and after a failed train each gets its own run again.)
stop_own_runs() {
  local sha runs run
  while read -r sha; do
    [ -z "$sha" ] && continue
    runs=$(api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?head_sha=$sha&per_page=20" \
      --jq '.workflow_runs[] | select(.status != "completed") | .id') || continue
    for run in $runs; do
      api write -X POST "repos/$GH_REPO/actions/runs/$run/cancel" --silent && echo "Stopped run $run"
    done
  done < <(printf '%s\n' "$queue" | cut -d' ' -f2)
}

if git rev-parse --verify --quiet "origin/$train" > /dev/null; then
  ci=$(ci_of "$train" branch) || { [ $? -eq 75 ] && busy "the train"; ci=unknown; }
  case "$ci" in
    none)
      GH_TOKEN=$WRITE_TOKEN gh workflow run ci.yml --repo "$GH_REPO" --ref "$train" && echo "Started CI on $train"
      exit 0 ;;
    running|unknown) echo "$train is in CI; nothing to do until it finishes"; stop_own_runs; exit 0 ;;
    success)
      # Land it: each pull request squash-merged in the train's order, at the commit the train carried.
      landed=0
      while read -r number sha; do
        [ -z "$number" ] && continue
        if api write -X PUT "repos/$GH_REPO/pulls/$number/merge" -f merge_method=squash -f sha="$sha" --silent; then
          echo "#$number merged from the train"; landed=$((landed + 1))
          say "$sha" success "Merged from the train" "$train"
        else
          [ $? -eq 75 ] && busy "merging #$number"
          echo "::warning::#$number couldn't be merged from the train (a new push, or it was closed); it and the ones after it wait for the next train"
          break
        fi
      done < <(riders_of "origin/$train")
      remote --delete "$train" 2>/dev/null
      echo "The train landed $landed pull requests"
      exit 0 ;;
    *)
      echo "::warning::$train failed CI ($ci), so the queue goes one pull request at a time until master moves"
      while read -r number sha; do
        say "$sha" failure "The train's CI failed, so pull requests go one at a time until one merges" "$train"
      done < <(riders_of "origin/$train")
      [ -z "$queue" ] && exit 0
      single "$queue"
      exit 0 ;;
  esac
fi

[ -z "$queue" ] && { echo "No pull requests with auto-merge on"; exit 0; }

# Who boards: not the ones whose own CI failed on their current commit.
riders=""
while read -r number sha; do
  ci=$(ci_of "$sha") || { [ $? -eq 75 ] && busy "#$number"; ci=unknown; }
  case "$ci" in
    failure|timed_out|action_required) echo "#$number stays off the train: its own CI is $ci" ;;
    *) riders+="$number $sha"$'\n' ;;
  esac
done <<< "$queue"
riders=$(printf '%s' "$riders" | sed '/^$/d')
count=$(printf '%s\n' "$riders" | grep -c . || true)
if [ "$count" -lt 2 ]; then
  [ "$count" -eq 1 ] && single "$riders"
  exit 0
fi

# The route with the fewest conflicts. A trial merge of every pair (from where the two parted, nothing written; a base
# of master would call every file master changed since the older branch a clash) says which pull
# requests clash. Then, over and over, the one that clashes with the fewest of those still waiting boards and the
# ones it clashes with are left for the next train, so one pull request that clashes with four doesn't keep the four
# off. Ties go to the one sharing the fewest changed files with the others, then to the oldest.
work=$(mktemp -d)
while read -r number sha; do
  git cat-file -e "$sha^{commit}" 2>/dev/null || git fetch --quiet origin "$sha"
  git diff --name-only "origin/master...$sha" > "$work/files-$number"
  : > "$work/clash-$number"
done <<< "$riders"
clean() { git merge-tree --write-tree "$@" > /dev/null 2>&1; }
left=""
while read -r number sha; do
  if clean origin/master "$sha"; then left+="$number $sha"$'\n'
  else echo "::warning::#$number doesn't merge cleanly with master, so it can't board; merge master into its branch"; fi
done <<< "$riders"
left=$(printf '%s' "$left" | sed '/^$/d')
while read -r a sha_a; do
  while read -r b sha_b; do
    [ -n "$a" ] && [ -n "$b" ] && [ "$a" -lt "$b" ] || continue
    clean "$sha_a" "$sha_b" || { echo "$b" >> "$work/clash-$a"; echo "$a" >> "$work/clash-$b"; }
  done <<< "$left"
done <<< "$left"
order=""
while [ -n "$left" ]; do
  pick=$(while read -r number sha; do
    clashes=$(grep -cxFf <(printf '%s\n' "$left" | cut -d' ' -f1) "$work/clash-$number" || true)
    others=$(printf '%s\n' "$left" | cut -d' ' -f1 | grep -vx "$number" | sed "s|^|$work/files-|" | xargs -r cat | sort -u)
    overlap=$(grep -cxFf <(printf '%s\n' "$others") "$work/files-$number" || true)
    echo "$clashes $overlap $number $sha"
  done <<< "$left" | sort -n -k1,1 -k2,2 -k3,3 | head -1 | cut -d' ' -f3-)
  order+="$pick"$'\n'
  picked=${pick%% *}
  for out in $(cat "$work/clash-$picked"); do
    printf '%s\n' "$left" | grep -q "^$out " && echo "::notice::#$out clashes with #$picked, which boards first; #$out waits for the next train"
  done
  left=$(printf '%s\n' "$left" | awk -v picked="$picked" 'FILENAME != "-" { out[$1] = 1; next } $1 != picked && !($1 in out)' "$work/clash-$picked" -)
  left=$(printf '%s' "$left" | sed '/^$/d')
done
order=$(printf '%s' "$order" | sed '/^$/d')
[ -z "$order" ] && { echo "No pull request merges cleanly with master"; exit 0; }

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
git checkout --quiet -B "$train" origin/master
boarded=0
aboard=""
first=""
while read -r number sha; do
  [ -z "$first" ] && first="$number $sha"
  if git merge --quiet --no-ff -m "Train: #$number $sha" "$sha" > /dev/null 2>&1; then
    echo "#$number boards"; boarded=$((boarded + 1)); aboard+="$number $sha"$'\n'
  else
    git merge --abort 2>/dev/null || git reset --quiet --hard
    echo "::warning::#$number doesn't merge cleanly with master and the pull requests ahead of it, so it waits for the next train"
  fi
done <<< "$order"

if [ "$boarded" -lt 2 ]; then
  echo "Fewer than two pull requests fit on a train; going one at a time"
  single "$queue"
  exit 0
fi

remote "HEAD:refs/heads/$train" || { echo "::error::Couldn't push $train"; exit 1; }
# Started with the queue token: a run the workflow's own token starts sends no "completed" event when it ends, and that
# event is what brings the queue back to land the train.
GH_TOKEN=$WRITE_TOKEN gh workflow run ci.yml --repo "$GH_REPO" --ref "$train" \
    -f train="$(printf '%s' "$aboard" | sed 's/^\([0-9]*\) .*/#\1/' | paste -sd' ' -)" ||
  { echo "::error::Couldn't start CI on $train"; exit 1; }
echo "$train left with $boarded pull requests; CI is running on it"

# Each pull request says where it stands, and the run's summary lists the train.
names=$(printf '%s' "$aboard" | sed 's/^\([0-9]*\) .*/#\1/' | paste -sd' ' -)
while read -r number sha; do
  [ -z "$number" ] && continue
  if printf '%s' "$aboard" | grep -q "^$number "; then
    say "$sha" pending "On a train with $names: one CI run tests them together, then they merge" "$train"
  else
    say "$sha" pending "Waiting for the next train (this one carries $names)" "$train"
  fi
done <<< "$queue"
{
  echo "### Merge train left with $names"
  echo "CI: https://github.com/$GH_REPO/actions/workflows/ci.yml?query=branch%3A${train//\//%2F}"
} >> "${GITHUB_STEP_SUMMARY:-/dev/null}"

stop_own_runs
exit 0
