-- V3: the record of AI calls takes the exact name a provider gives its model, such as @cf/google/gemma-4-26b-a4b-it. Nothing calls a model yet.
-- NOT for the live database before V3 is released: docs/v3/roadmap.md. It changes one rule of one column, and no row, function, policy or right.
-- Only a database that calls itself disposable takes this (scripts/setup_test_db.sh). The live one doesn't, so a mistaken "supabase db push" stops here and changes nothing.
do $$ begin
  if coalesce(current_setting('verity.disposable', true), '') <> 'yes' then raise exception 'V3 migrations are only for disposable databases: docs/v3/architecture.md'; end if;
end $$;

-- Parts divided by "/", and before them perhaps one that begins with "@". A part is letters and digits, with single . _ : or - between them.
-- One statement, so there is no moment without a rule. A row that breaks the new one stops it, and then nothing has changed.
-- To go back, as long as no name with "@" is recorded: the same statement with check (model ~ '^[A-Za-z0-9._:/-]{1,80}$').
alter table app.ai_calls
  drop constraint ai_calls_model_check,
  add constraint ai_calls_model_check check (length(model) <= 80
    and model ~ '^(?:@[A-Za-z0-9]+(?:[._:-][A-Za-z0-9]+)*/)?[A-Za-z0-9]+(?:[._:-][A-Za-z0-9]+)*(?:/[A-Za-z0-9]+(?:[._:-][A-Za-z0-9]+)*)*$');
