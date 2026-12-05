namespace KScript.Docs
{
    /// <summary>
    /// A full example for each built-in error type that a script meets or throws itself: what raises it, how to catch it,
    /// and the value each line prints with why. The editor's docs popup and the error type pages show them, and the
    /// docs tests run every one.
    /// </summary>
    public static class ErrorExamples
    {
        public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Error"] = """
try {
  throw Validation(message: 'The name is too short')
} catch Error as err {
  echo $err.type                   // 'Validation': catch Error catches every error
  echo $err->chain()               // Validation, Error: the types it is, nearest first
}
""",
            ["Type"] = """
fn double(amount: int) {
  return $amount * 2
}

$order = '{ "amount": "21", "extra": "lots" }'->convert(from: json)
try {
  echo @double($order.amount)      // 42 because the text '21' converts to the int 21
  echo @double($order.extra)       // never printed: 'lots' isn't a whole number
} catch Type as err {
  echo $err.type                   // 'Type' because the value is the wrong type
}
""",
            ["Shape"] = """
type Repo {
  name: string
  stars: int
}

$reply = '{ "name": "kscript", "stars": "lots" }'

try {
  $repo = $reply->convert(from: json, as: Repo)
  echo $repo.stars            // never reached: the line above throws
} catch Shape as err {
  echo $err.message           // names the type, then one line per problem
  echo $err.problems[0].field // 'stars' because 'lots' isn't a whole number
}

$fixed = '{ "name": "kscript", "stars": "42" }'->convert(from: json, as: Repo)
echo $fixed.stars + 1         // 43 because the text '42' became the int 42
echo Repo->check({ name: 'kscript', stars: 'lots' })->count() // 1, and nothing is thrown
""",
            ["Null"] = """
$profile = '{ "name": "Ada", "nickname": null }'->convert(from: json)

try {
  echo $profile.nickname->upper()  // never printed: there is no nickname to change
} catch Null as err {
  echo $err.type                   // 'Null' because the value is null
}
echo ($profile.nickname ?? $profile.name)->upper() // 'ADA' because ?? gives a value in place of null
""",
            ["Math"] = """
$slices = 0

try {
  echo 12 / $slices                // never printed: there is no answer to 12 / 0
} catch Math as err {
  echo $err.message                // says why the calculation has no answer
}
echo 12 / 4                        // 3 because 12 shares out evenly into 4
""",
            ["Json"] = """
$reply = '{ "fruit": "plum", '

try {
  $order = $reply->convert(from: json)
  echo $order.fruit                // never printed: the text above isn't finished JSON
} catch Json as err {
  echo $err.type                   // 'Json' because the closing brace is missing
  echo $err->is(Format)            // true because Json extends Format
}
""",
            ["FileNotFound"] = """
import KScript.IO

try {
  echo @read_text('missing.txt')   // never printed: there is no such file
} catch FileNotFound as err {
  echo $err.type                   // 'FileNotFound'
  echo $err->is(IO)                // true because FileNotFound extends IO
}
""",
            ["Validation"] = """
fn rename(name: string) {
  if $name->count() < 3 {
    throw Validation(message: 'Names need at least 3 letters')
  }
  return $name->title()
}

try {
  echo @rename('ada lovelace') // 'Ada Lovelace' because the name is long enough
  echo @rename('al')           // never printed: 'al' has only 2 letters
} catch Validation as err {
  echo $err.message            // 'Names need at least 3 letters'
  echo $err.status             // 422, so a web route answers Unprocessable
}
""",
            ["BadRequest"] = """
fn page_number(text: string) {
  if !$text->is_numeric() {
    throw BadRequest(message: "The page must be a number, not '{ $text }'")
  }
  return $text as int
}

try {
  echo @page_number('3')           // 3 because '3' is a whole number
  echo @page_number('last')        // never printed: 'last' isn't a number
} catch BadRequest as err {
  echo $err.message                // The page must be a number, not 'last'
  echo $err.status                 // 400, so a web route answers Bad Request
}
""",
            ["Unauthorized"] = """
fn dashboard(user: string?) {
  if $user == null {
    throw Unauthorized(message: 'Sign in to see the dashboard')
  }
  return "Welcome back, { $user }"
}

try {
  echo @dashboard('Ada')           // Welcome back, Ada because someone is signed in
  echo @dashboard(null)            // never printed: nobody is signed in
} catch Unauthorized as err {
  echo $err.message                // Sign in to see the dashboard
  echo $err.status                 // 401, so a web route answers Unauthorized
}
""",
            ["Forbidden"] = """
fn delete_post(role: string) {
  if $role != 'editor' {
    throw Forbidden(message: 'Only editors can delete posts')
  }
  return 'Deleted'
}

try {
  echo @delete_post('editor')      // Deleted because editors may delete
  echo @delete_post('reader')      // never printed: readers may not
} catch Forbidden as err {
  echo $err.message                // Only editors can delete posts
  echo $err.status                 // 403: signed in, but not allowed
}
""",
            ["NotFound"] = """
$people = { 7: 'Ada', 9: 'Grace' }

fn find_person(id: int) {
  if !$people->has($id) {
    throw NotFound(message: "No person has id { $id }")
  }
  return $people[$id]
}

try {
  echo @find_person(9)             // 'Grace' because id 9 is in the list
  echo @find_person(4)             // never printed: id 4 isn't
} catch NotFound as err {
  echo $err.message                // 'No person has id 4'
  echo $err.status                 // 404, so a web route answers Not Found
}
""",
            ["Conflict"] = """
$taken = ['ada', 'grace']

fn sign_up(handle: string) {
  if $taken->contains($handle) {
    throw Conflict(message: "The handle '{ $handle }' is taken")
  }
  return "Welcome, { $handle }"
}

try {
  echo @sign_up('linus')           // Welcome, linus because nobody has that handle
  echo @sign_up('ada')             // never printed: ada is already taken
} catch Conflict as err {
  echo $err.message                // The handle 'ada' is taken
  echo $err.status                 // 409, so a web route answers Conflict
}
""",
            ["TooManyRequests"] = """
$sent_today = 5

fn send_code() {
  if $sent_today >= 5 {
    throw TooManyRequests(message: 'Try again tomorrow: 5 codes a day')
  }
  return 'Code sent'
}

try {
  echo @send_code()                // never printed: 5 codes were sent today
} catch TooManyRequests as err {
  echo $err.message                // Try again tomorrow: 5 codes a day
  echo $err.status                 // 429, so a web route answers Too Many Requests
}
""",
        };
    }
}
