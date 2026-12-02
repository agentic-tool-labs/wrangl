// ah2-856 S1: the mock serves a member's display name on its member: slice, and its member-rename finds a member by real name only.
import { test } from "node:test";
import assert from "node:assert/strict";
import { createMock } from "../../web/mock/model.mjs";
import { TEAM, memberOfParty } from "../../web/mock/fixture.mjs";

test("the mock serves a member's display name and member-rename sets and clears it by real name only", () => {
  const model = createMock();
  const id = memberOfParty("implementor-1");
  assert.equal(model.slice(id).body.display_name, "Winston");
  assert.equal(model.slice(id).body.name, "implementor-1");
  assert.equal(model.slice(memberOfParty("reviewer")).body.display_name, null);

  assert.equal(model.renameMember(TEAM, "implementor-1", "Ada"), null);
  assert.equal(model.slice(id).body.display_name, "Ada");

  // negative: a display name is not a member name, and another team is not this one; nothing changes
  assert.equal(model.renameMember(TEAM, "Ada", "Bob"), "not-found");
  assert.equal(model.renameMember("no-such-team", "implementor-1", "Bob"), "unknown-team");
  assert.equal(model.slice(id).body.display_name, "Ada");

  assert.equal(model.renameMember(TEAM, "implementor-1", null), null);
  assert.equal(model.slice(id).body.display_name, null);
});
