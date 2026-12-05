#!/usr/bin/env bash
# The merge queue (update-prs.yml runs this in a full checkout of master). See that file for when it runs and why.
#
# A train: the waiting pull requests that merge cleanly are merged into one branch, train/<master's sha>, opened as
# a draft pull request "Merge train: #a #b", and the full CI runs once on it. A pull request's own run is only a
# quick gate (ci.yml, "PR check"). When the train passes, each rider's "CI result" (the check the "main" ruleset
# requires) is marked passed and the riders are squash-merged in the train's order, which gives master exactly the
# tree CI tested; then the train closes. So a pull request merges only after a train tested it, and seven waiting
# pull requests cost one full CI run, not seven.
#
# Who boards: open, ready pull requests into master with auto-merge on, whose own gate passed. The ones that share
# the fewest changed files with the others board first, then the oldest. One that doesn't merge cleanly onto the
# train waits for the next (after the ones it clashes with have landed, its branch needs master merged in).
#
# When a train of several fails, nobody is blamed yet: each pull request then rides a train of its own, oldest first,
# until one passes and merges (master moves, and trains start again). One that fails alone is the culprit: its
# "Merge train" line goes red and it stays off trains until it gets a new commit.
#
# Each pull request has a "Merge train" line in its checks: waiting, on a train, merged, or failed alone.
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
  local url="https://github.com/$GH_REPO/actions/workflows/update-prs.yml" now
  now=$(api read "repos/$GH_REPO/commits/$1/statuses?per_page=100" \
    --jq '[.[] | select(.context == "Merge train")][0] | "\(.state) \(.description)"' 2>/dev/null)
  [ "$now" = "$2 ${3:0:140}" ] && return 0
  [ -n "${4:-}" ] && url=$(train_page "$4")
  api read -X POST "repos/$GH_REPO/statuses/$1" -f context="Merge train" -f state="$2" \
    -f description="${3:0:140}" -f target_url="$url" --silent 2>/dev/null || true
}
# standing SHA: the state of a commit's "Merge train" line (pending, success, failure), or nothing.
standing() {
  api read "repos/$GH_REPO/commits/$1/statuses?per_page=100" \
    --jq '[.[] | select(.context == "Merge train")][0].state // empty' 2>/dev/null
}
# The page that shows a train: its pull request, or its CI runs if it has none.
train_page() {
  local page
  page=$(api read "repos/$GH_REPO/pulls?head=${GH_REPO%%/*}:$1&state=all&per_page=1" --jq '.[0].html_url // empty' 2>/dev/null)
  echo "${page:-https://github.com/$GH_REPO/actions/workflows/ci.yml?query=branch%3A${1//\//%2F}}"
}
# stop RUN: ends a run for good. A plain cancel still runs the "CI result" job, which then reports a failure, and a
# run the queue stopped to make room for a train hasn't failed.
stop() {
  api write -X POST "repos/$GH_REPO/actions/runs/$1/force-cancel" --silent 2>/dev/null ||
    api write -X POST "repos/$GH_REPO/actions/runs/$1/cancel" --silent
}
# only_master_merged OLD NEW: NEW is OLD with nothing but master merged into it, by merges git makes by itself (no
# hand-resolved conflict, no other commit), at most five of them.
only_master_merged() {
  local at=$2 hops=0 first second
  git cat-file -e "$2^{commit}" 2>/dev/null || git fetch --quiet origin "$2" || return 1
  while [ "$(git rev-parse "$at")" != "$1" ]; do
    hops=$((hops + 1)); [ $hops -le 5 ] || return 1
    first=$(git rev-parse --verify --quiet "$at^1") && second=$(git rev-parse --verify --quiet "$at^2") || return 1
    git rev-parse --verify --quiet "$at^3" > /dev/null && return 1
    git merge-base --is-ancestor "$second" origin/master || return 1
    [ "$(git merge-tree --write-tree "$first" "$second" 2>/dev/null)" = "$(git rev-parse "$at^{tree}")" ] || return 1
    at=$first
  done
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
              | select(.head.repo.full_name == "'"$GH_REPO"'") | select(.head.ref | startswith("train/") | not)
              | "\(.number) \(.head.sha)"'
}

# ci_of SHA|BRANCH KIND: none, running, or the conclusion of the newest CI run for a commit or a branch.
ci_of() {
  local query="head_sha=$1"
  [ "${2:-}" = branch ] && query="branch=$1"
  api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?$query&per_page=1" \
    --jq '.workflow_runs[0] | if . == null then "none" elif .status != "completed" then "running" else .conclusion end'
}

queue=$(list_queue) ||
  { [ $? -eq 75 ] && busy "the queue"; echo "::error::Couldn't list the open pull requests"; exit 1; }

git fetch --quiet origin master '+refs/heads/train/*:refs/remotes/origin/train/*' --prune
master=$(git rev-parse origin/master)
base="train/${master:0:12}"
remote() { git -c "http.https://github.com/.extraheader=" push --quiet "https://x-access-token:${WRITE_TOKEN}@github.com/${GH_REPO}.git" "$@"; }
# Removes a train's branch, which closes its pull request, and stops what is left of its CI.
scrap() {
  local run
  for run in $(api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?branch=$1&per_page=20" \
      --jq '.workflow_runs[] | select(.status != "completed") | .id'); do
    stop "$run"
  done
  remote --delete "$1" 2>/dev/null
}

# Trains built on an older master tested a tree master no longer leads to. This master's trains are $base (the
# first) and $base-<number> (a pull request alone, after the first failed).
trains=""
for branch in $(git for-each-ref --format='%(refname:lstrip=3)' refs/remotes/origin/train/); do
  case "$branch" in
    "$base"|"$base"-*) trains+="$branch"$'\n' ;;
    *) scrap "$branch" && echo "Removed the stale $branch and stopped its CI" ;;
  esac
done

failed=""
for train in $trains; do
  ci=$(ci_of "$train" branch) || { [ $? -eq 75 ] && busy "the train"; ci=unknown; }
  case "$ci" in
    none)
      # Just opened and its run hasn't appeared yet, or it has no pull request and needs its CI started.
      case "$(train_page "$train")" in */pull/*) echo "$train has just left; its CI is starting"; exit 0 ;; esac
      GH_TOKEN=$WRITE_TOKEN gh workflow run ci.yml --repo "$GH_REPO" --ref "$train" -f train="$train" && echo "Started CI on $train"
      exit 0 ;;
    running|unknown) echo "$train is in CI; nothing to do until it finishes"; exit 0 ;;
    success)
      # Land it: each rider's required check is marked passed (the train's run stands for it), then it is
      # squash-merged at the commit the train carried, in the train's order.
      landed=0
      page=$(train_page "$train")
      while read -r number sha; do
        [ -z "$number" ] && continue
        # "Update branch" pressed on a rider while the train ran: the same change with master merged in, which the
        # train had under it anyway, so it lands at its new commit.
        now=$(api read "repos/$GH_REPO/pulls/$number" --jq .head.sha) || now=$sha
        if [ "$now" != "$sha" ] && only_master_merged "$sha" "$now"; then
          echo "#$number had master merged in while it rode; landing it at ${now:0:8}"; sha=$now
        fi
        api read -X POST "repos/$GH_REPO/statuses/$sha" -f context="CI result" -f state=success \
          -f description="Passed on the merge train" -f target_url="$page" --silent 2>/dev/null || true
        # (With its check passed, GitHub's own auto-merge may get there first, and a merge right after another can be
        # refused once while GitHub catches up.)
        if api write -X PUT "repos/$GH_REPO/pulls/$number/merge" -f merge_method=squash -f sha="$sha" --silent ||
           { sleep 5; [ "$(api read "repos/$GH_REPO/pulls/$number" --jq .merged)" = true ]; } ||
           api write -X PUT "repos/$GH_REPO/pulls/$number/merge" -f merge_method=squash -f sha="$sha" --silent; then
          echo "#$number merged from the train"; landed=$((landed + 1))
          say "$sha" success "Passed on the merge train and merged" "$train"
        else
          [ $? -eq 75 ] && busy "merging #$number"
          echo "::warning::#$number couldn't be merged from the train (a new push, or it was closed); it and the ones after it wait for the next train"
          break
        fi
      done < <(riders_of "origin/$train")
      for old in $trains; do scrap "$old"; done
      echo "The train landed $landed pull requests"
      exit 0 ;;
    *)
      failed+="$train"$'\n'
      riders=$(riders_of "origin/$train")
      if [ "$(printf '%s\n' "$riders" | grep -c .)" -eq 1 ]; then
        read -r number sha <<< "$riders"
        say "$sha" failure "Failed the full CI on a train of its own: see the train's checks" "$train"
        echo "#$number failed alone on $train"
      else
        echo "::warning::$train failed CI ($ci), so its pull requests ride alone until one passes"
        while read -r number sha; do
          say "$sha" pending "Waiting: the train failed, so each pull request now rides alone to find which one broke it" "$train"
        done <<< "$riders"
      fi ;;
  esac
done

[ -z "$queue" ] && { echo "No pull requests with auto-merge on"; exit 0; }

# Who boards: its own gate passed, and it hasn't failed alone on this commit.
riders=""
while read -r number sha; do
  ci=$(ci_of "$sha") || { [ $? -eq 75 ] && busy "#$number"; ci=unknown; }
  if [ "$(standing "$sha")" = failure ]; then echo "#$number stays off: it failed alone on a train and has no new commit"; continue; fi
  case "$ci" in
    success) riders+="$number $sha"$'\n' ;;
    running|none|unknown) say "$sha" pending "Waiting: boards a train once its PR check has passed"; echo "#$number: its PR check hasn't finished" ;;
    cancelled)
      # Stopped part-way (by hand, or by the queue before pull requests had a quick gate): run it again.
      run=$(api read "repos/$GH_REPO/actions/workflows/ci.yml/runs?head_sha=$sha&per_page=1" --jq '.workflow_runs[0].id')
      [ -n "$run" ] && api write -X POST "repos/$GH_REPO/actions/runs/$run/rerun" --silent && echo "#$number: its cancelled PR check was started again"
      say "$sha" pending "Waiting: boards a train once its PR check has passed" ;;
    *) echo "#$number stays off the train: its PR check is $ci" ;;
  esac
done <<< "$queue"
riders=$(printf '%s' "$riders" | sed '/^$/d')
[ -z "$riders" ] && { echo "Nobody is ready to board"; exit 0; }

git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
while read -r number sha; do
  git cat-file -e "$sha^{commit}" 2>/dev/null || git fetch --quiet origin "$sha"
done <<< "$riders"
clean() { git merge-tree --write-tree "$@" > /dev/null 2>&1; }

if [ -n "$failed" ]; then
  # A train failed on this master: one pull request at a time, each on a train of its own, oldest first.
  order=""
  while read -r number sha; do
    git rev-parse --verify --quiet "origin/$base-$number" > /dev/null && continue
    clean origin/master "$sha" || { echo "::warning::#$number doesn't merge cleanly with master; merge master into its branch"; continue; }
    order="$number $sha"; train="$base-$number"; break
  done <<< "$riders"
  [ -z "$order" ] && { echo "Every pull request that is ready has had its own train on this master"; exit 0; }
else
  train=$base
  # The route with the fewest conflicts. A trial merge of every pair (from where the two parted, nothing written; a
  # base of master would call every file master changed since the older branch a clash) says which pull requests
  # clash. Then, over and over, the one that clashes with the fewest of those still waiting boards and the ones it
  # clashes with are left for the next train, so one pull request that clashes with four doesn't keep the four off.
  # Ties go to the one sharing the fewest changed files with the others, then to the oldest.
  work=$(mktemp -d)
  left=""
  while read -r number sha; do
    git diff --name-only "origin/master...$sha" > "$work/files-$number"
    : > "$work/clash-$number"
    if clean origin/master "$sha"; then left+="$number $sha"$'\n'
    else echo "::warning::#$number doesn't merge cleanly with master, so it can't board; merge master into its branch"
         say "$sha" pending "Waiting: it conflicts with master, so master needs merging into its branch"; fi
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
fi

git checkout --quiet -B "$train" origin/master
aboard=""
while read -r number sha; do
  if git merge --quiet --no-ff -m "Train: #$number $sha" "$sha" > /dev/null 2>&1; then
    echo "#$number boards"; aboard+="$number $sha"$'\n'
  else
    git merge --abort 2>/dev/null || git reset --quiet --hard
    echo "::warning::#$number doesn't merge cleanly with master and the pull requests ahead of it, so it waits for the next train"
  fi
done <<< "$order"
[ -z "$aboard" ] && { echo "Nothing fits on a train"; exit 0; }

remote "HEAD:refs/heads/$train" || { echo "::error::Couldn't push $train"; exit 1; }
# The train is a draft pull request, so it shows in the list with its riders and its checks, and its CI is the pull
# request's own run. Opened with the queue token: what the workflow's own token opens starts no CI, and sends no
# "completed" event to bring the queue back to land the train. A draft without auto-merge never joins the queue.
names=$(printf '%s' "$aboard" | sed 's/^\([0-9]*\) .*/#\1/' | paste -sd' ' -)
body="The merge queue made this to run the full CI on these pull requests together, in this order:"$'\n\n'
body+=$(printf '%s' "$aboard" | sed 's/^\([0-9]*\) .*/- #\1/')$'\n\n'
body+="**Do not merge this or mark it ready.** When its checks pass, each pull request above is squash-merged and this closes by itself. It can't pass the required check, and it goes back to draft if marked ready. A merge by hand into master while it runs scraps it and starts a new train."
if api write -X POST "repos/$GH_REPO/pulls" -f title="Merge train: $names" -f head="$train" -f base=master \
    -f body="$body" -F draft=true --silent; then
  echo "Opened the train's pull request"
else
  GH_TOKEN=$WRITE_TOKEN gh workflow run ci.yml --repo "$GH_REPO" --ref "$train" -f train="$names" ||
    { echo "::error::Couldn't start CI on $train"; exit 1; }
fi
echo "$train left with $names; the full CI is running on it"

# Each pull request says where it stands, and the run's summary lists the train.
while read -r number sha; do
  [ -z "$number" ] && continue
  if printf '%s' "$aboard" | grep -q "^$number "; then
    say "$sha" pending "Running the full CI on a merge train with $names" "$train"
  else
    say "$sha" pending "Waiting for the next train (this one carries $names)" "$train"
  fi
done <<< "$riders"
{
  echo "### Merge train left with $names"
  train_page "$train"
} >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
exit 0
