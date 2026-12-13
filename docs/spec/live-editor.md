# Authoring inside an open editor

The open window owns its ProjectDocument, including unsaved changes. An assistant can inspect a snapshot and submit a declarative edit plan. The existing AuthoringExecutor validates the complete plan on a copy. No project files are opened for writing by the assistant.

Each proposal is bound to the open document and its revision. Executing a command, undo, redo or a change to available assets invalidates that revision. Saving alone does not change content. The preview and the private validated copy are independent. The author accepts the proposal once or discards it. Accepting changes both the room and the scene in one undo step and emits one document change. Rejected, stale and discarded plans leave both history stacks intact. Saving and publishing remain separate editor operations.

The resident and the authoring assistant have different authorities. The resident observes a running world and chooses available actions. The authoring assistant works on editable project data. Neither can promote a proposed edit to a published package.
