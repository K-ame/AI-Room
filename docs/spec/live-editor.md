# Authoring inside an open editor

The open window owns its ProjectDocument, including unsaved changes. An external author can inspect a snapshot and execute a declarative edit plan. The existing AuthoringExecutor validates the complete plan on a copy. No project files are opened for writing by the assistant.

Each proposal is bound to the open document and its revision. Executing a command, undo, redo or a change to available assets invalidates that revision. Saving alone does not change content. The preview and the private validated copy are independent. An external author applies the validated result directly without a modal prompt. An optional dry run returns a separate preview. Applying changes both the room and the scene in one undo step and emits one document change. Rejected, stale and discarded plans leave both history stacks intact. Save and export are independent commands in the same session.

The resident and the authoring assistant have different authorities. The resident observes a running world and chooses available actions. The authoring assistant works on editable project data. Neither can promote a proposed edit to a published package.

## New projects

`airoom-edit create --project <new-directory> --id <package-id> --title <title> [--author <name>]` creates an empty project with an editable main camera, ambient lighting and an assets folder. Publish the directory only after all definitions have been written. Never overwrite a pre-existing project. Use NOASSERTION as the initial license identifier until the author specifies terms. No sample identity, assets or distribution rights are inherited.

## Live commands

Every response names the open session revision, dirty bit, undo and redo availability and selection key. Inspect reads the in-memory room, scene, asset inventory and validation. Catalog returns the same operation vocabulary as the offline CLI. Apply, undo, redo, import, save, export and close require the current revision. Apply takes an edit plan with up to 512 operations. Dry runs never mutate history. Stale writers must inspect again. Select and capture address the editor surface. Closing with unsaved work is refused.

Rehearse runs a private snapshot through World using a manual clock, returning the actual allowable targets, contact checkpoints and outcome. Omit the verb and target for automatic selection or name a specific activity or prop. No effect can reach the editor's initial state.

## Local connection

Use `airoom-edit live --project <dir> inspect` for an open session. Pass `--request -` to read a JSON argument object on standard input or name a file. The action is the positional command. Pass `--revision` or include revision in the object, never both. Standard output is one JSON response. A failed response exits 1.

The editor listens on a current-user named pipe derived from the full project path. Each connection exchanges one length-prefixed UTF-8 request and one response, capped at 2 MiB and 16 MiB respectively. There is no network listener. Clients must inspect after a disconnect or timeout before retrying a mutation.
