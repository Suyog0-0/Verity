-- One PRIVATE bucket. No policies are added to storage.objects, so anon and signed-in browsers have no
-- direct access: the only way in is a short-lived URL that the API signs for one exact object.
-- Phase 3 uses incoming/. The prefixes processed/, reports/ and rejected/ are reserved for later phases.
insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values ('verity-data', 'verity-data', false, 52428800, array['text/csv'])
on conflict (id) do nothing;

do $$
begin
  if (select public from storage.buckets where id = 'verity-data') then
    raise exception 'bucket verity-data exists and is public; refusing to continue';
  end if;
end $$;
