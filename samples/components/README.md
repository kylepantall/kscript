# One component, every screen

A recipe card written once, in [`_components/recipe-card.kscript`](_components/recipe-card.kscript), and drawn in four places. The component has one `render` for each place, and they share its inputs, its `open` state and its `Recipe` type.

| `render` | Where it draws | Shown by |
| --- | --- | --- |
| `` fn render() => ```html `` | A web page | `index.html`: `<recipe-card recipe="{$pancakes}" servings="{4}" />` |
| `fn render(window)` | A desktop app window | `desktop.kscript`: `RecipeCard(recipe: $pancakes, servings: 4)` inside `Window` |
| `fn render(terminal)` | The terminal | `print.kscript`: `RecipeCard(recipe: $flapjacks, compact)` on its own |
| `fn render(document)` | A PDF or Markdown document | `book.kscript`: `RecipeCard(recipe: $pancakes)` inside `Document` |

The inputs are named arguments, and `compact` is a flag: it is written on its own for true, as `compact` on the page tag and in a call. The recipes live in [`lib/recipes.kscript`](lib/recipes.kscript), which every version imports.

Run each from this folder (`samples/components`):

```sh
kscript serve .            # the page, at http://localhost:8080
kscript desktop.kscript    # the desktop window
kscript print.kscript      # the terminal
kscript book.kscript       # saves recipes.pdf and prints the Markdown
kscript test .             # clicks the page, runs the terminal version, builds the document
```

See [Components in windows and the terminal](../../docs/components.md#components-in-windows-and-the-terminal) and [Components in documents](../../docs/components.md#components-in-documents) for the rules.
