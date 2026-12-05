-- Realistic demo data for one barangay: Malanday, Marikina City.
-- Run once on an empty, migrated PostgreSQL/PostGIS database as its administrator
-- (psql, or the Supabase SQL editor). Deterministic: the same script gives the same rows.
--
-- Every person is fictional: names are random combinations of common Filipino given names
-- and surnames, residents have no phone numbers, and staff accounts cannot sign in
-- (create a real administrator afterwards with `dotnet run -- --create-admin <username>`).
-- Streets and puroks follow the barangay's layout so locations, maps and search look real.
--
-- Shape of the data (two years, 2025-01-01 to 2026-12-04):
--   * about 2,550 blotter entries, weighted by what barangay desks actually log:
--     noise and drinking disturbances, unpaid debts (utang), neighbour quarrels, petty theft;
--   * more entries in the evening, on weekends and in December (holiday drinking, fireworks);
--   * older cases are mostly settled (amicable settlement under the Katarungang Pambarangay),
--     dismissed or referred; recent cases are still pending or under mediation;
--   * 14 staff accounts, 900 residents, map points for about 70% of entries, 18 advisories.
BEGIN;

DO $empty$
BEGIN
    IF EXISTS (SELECT FROM public."Officers") OR EXISTS (SELECT FROM public."Residents")
        OR EXISTS (SELECT FROM public."BlotterRecords") OR EXISTS (SELECT FROM public."Announcements") THEN
        RAISE EXCEPTION 'Run this seed on an empty, migrated database.';
    END IF;
END
$empty$;

SELECT setseed(0.20261205);

-- Categories the application expects (Program.cs standardCategories).
INSERT INTO public."Categories" ("Name", "SeverityLevel")
SELECT name, severity FROM (VALUES
    ('Theft / Robbery', 3), ('Physical Injury / Assault', 4), ('Domestic Dispute', 3),
    ('Vandalism / Property Damage', 2), ('Disturbance of Peace / Noise', 1), ('Harassment', 2),
    ('Trespassing', 2), ('Fraud / Estafa', 2), ('Lost and Found', 1), ('Boundary Dispute', 1),
    ('Cyberbullying / Online Threats', 2), ('Other / Miscellaneous', 1)) AS c(name, severity)
WHERE NOT EXISTS (SELECT FROM public."Categories" existing WHERE existing."Name" = c.name);

-- Staff: barangay secretary and peace-and-order kagawad as administrators, desk officers and tanods.
INSERT INTO public."Officers" ("BadgeNumber", "FirstName", "LastName", "ActiveStatus", "Username", "PasswordHash", "Role")
VALUES
    ('MLD-ADM-001', 'Rosario', 'Dela Paz', true, 'rdelapaz', 'seed-account-no-login', 'Admin'),
    ('MLD-ADM-002', 'Ernesto', 'Villanueva', true, 'evillanueva', 'seed-account-no-login', 'Admin'),
    ('MLD-DO-001', 'Maricel', 'Santos', true, 'msantos', 'seed-account-no-login', 'Officer'),
    ('MLD-DO-002', 'Jonathan', 'Reyes', true, 'jreyes', 'seed-account-no-login', 'Officer'),
    ('MLD-DO-003', 'Lorna', 'Bautista', true, 'lbautista', 'seed-account-no-login', 'Officer'),
    ('MLD-DO-004', 'Arnel', 'Mendoza', true, 'amendoza', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-001', 'Rogelio', 'Cruz', true, 'rcruz', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-002', 'Danilo', 'Garcia', true, 'dgarcia', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-003', 'Mylene', 'Aquino', true, 'maquino', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-004', 'Ramon', 'Castillo', true, 'rcastillo', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-005', 'Teresita', 'Navarro', true, 'tnavarro', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-006', 'Wilfredo', 'Ramos', true, 'wramos', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-007', 'Jocelyn', 'Torres', false, 'jtorres', 'seed-account-no-login', 'Officer'),
    ('MLD-TN-008', 'Edgardo', 'Flores', true, 'eflores', 'seed-account-no-login', 'Officer');

CREATE TEMP TABLE seed_streets (purok int, street text) ON COMMIT DROP;
INSERT INTO seed_streets VALUES
    (1, 'M.H. del Pilar St.'), (1, 'Bonifacio St.'), (1, 'Market Rd.'),
    (2, 'Santan St.'), (2, 'Ilang-Ilang St.'), (2, 'Rosal St.'),
    (3, 'Sampaguita St.'), (3, 'Kamagong St.'), (3, 'Molave St.'),
    (4, 'Narra St.'), (4, 'Yakal St.'), (4, 'Acacia St.'),
    (5, 'Riverbanks Rd.'), (5, 'Ilog St.'), (5, 'Pampang St.'),
    (6, 'Bayabas St.'), (6, 'Mangga St.'), (6, 'Kasoy St.'),
    (7, 'Dahlia St.'), (7, 'Camia St.'), (7, 'Gumamela St.');

-- Residents: fictional names, house numbers on the barangay's streets, no contact numbers.
INSERT INTO public."Residents" ("FirstName", "LastName", "ContactNumber", "Address", "Zone")
SELECT
    (ARRAY['Maria','Jose','Juan','Ana','Mark','Angelica','John Paul','Kristine','Michael','Jennifer',
           'Ramil','Rowena','Christian','Shiela','Jerome','Princess','Rodel','Liza','Noel','Grace',
           'Romeo','Imelda','Raymond','Charmaine','Alvin','Marites','Jayson','Joy','Rey','Rachelle',
           'Bernard','Divina','Carlo','Hazel','Dennis','Mylene','Francis','Cecilia','Arvin','Lourdes',
           'Benjie','Nida','Paolo','Kimberly','Elmer','Analyn','Gilbert','Rosemarie','Jun','Erlinda'])[1 + floor(random() * 50)::int],
    (ARRAY['Santos','Reyes','Cruz','Bautista','Ocampo','Garcia','Mendoza','Torres','Tomas','Andrada',
           'Castillo','Flores','Villanueva','Ramos','Castro','Rivera','Aquino','Navarro','Salazar','Mercado',
           'De Guzman','Dela Cruz','Gonzales','Lopez','Hernandez','Perez','Pascual','Domingo','Manalo','Gutierrez',
           'Soriano','Valdez','Aguilar','Santiago','Fernandez','Marquez','Jimenez','Miranda','Mariano','Robles',
           'Cabrera','Sison','Enriquez','Panganiban','Dizon','Lim','Tan','Ignacio','Samonte','Evangelista'])[1 + floor(random() * 50)::int],
    NULL,
    (1 + floor(random() * 180)::int)::text || ' ' || s.street || ', Purok ' || s.purok || ', Malanday, Marikina City',
    'Purok ' || s.purok
FROM generate_series(1, 900) AS g(i)
CROSS JOIN LATERAL (SELECT purok, street FROM seed_streets ORDER BY random() + g.i * 0 LIMIT 1) AS s;

-- Incident dates: weighted toward evenings, weekends and December.
CREATE TEMP TABLE seed_incidents ON COMMIT DROP AS
WITH days AS (
    SELECT d::date AS day,
           1.0 + CASE WHEN extract(month FROM d) = 12 THEN 0.45 WHEN extract(month FROM d) IN (4, 5) THEN 0.15 ELSE 0 END
               + CASE WHEN extract(isodow FROM d) IN (5, 6, 7) THEN 0.35 ELSE 0 END AS weight
    FROM generate_series(date '2025-01-01', date '2026-12-04', interval '1 day') AS d
), candidates AS (
    -- One random draw per candidate slot (materialized so each row gets its own value).
    SELECT day, n, weight, random() AS draw FROM days CROSS JOIN generate_series(1, 8) AS n
), slots AS (
    SELECT day, n FROM candidates
    WHERE draw < weight * 0.42 / 1.25 * (1 + (day - date '2025-01-01') / 3000.0)
)
SELECT row_number() OVER (ORDER BY day, n) AS seq, day,
       -- Hour: night-heavy (drinking, noise), daytime peak for market and lost-and-found.
       (ARRAY[0,1,2,7,8,9,10,11,12,13,14,15,16,17,18,19,19,20,20,21,21,21,22,22,22,23,23])[1 + floor(random() * 27)::int] AS hour,
       floor(random() * 60)::int AS minute,
       random() AS pick_category, random() AS pick_story, random() AS pick_status, random() AS pick_extra
FROM slots;

CREATE TEMP TABLE seed_category_weights (name text, low numeric, high numeric) ON COMMIT DROP;
INSERT INTO seed_category_weights VALUES
    ('Disturbance of Peace / Noise', 0.00, 0.20), ('Fraud / Estafa', 0.20, 0.31),
    ('Theft / Robbery', 0.31, 0.42), ('Domestic Dispute', 0.42, 0.50),
    ('Harassment', 0.50, 0.58), ('Physical Injury / Assault', 0.58, 0.65),
    ('Lost and Found', 0.65, 0.72), ('Vandalism / Property Damage', 0.72, 0.78),
    ('Boundary Dispute', 0.78, 0.83), ('Cyberbullying / Online Threats', 0.83, 0.88),
    ('Trespassing', 0.88, 0.92), ('Other / Miscellaneous', 0.92, 1.01);

CREATE TEMP TABLE seed_records ON COMMIT DROP AS
SELECT i.seq, i.day, i.pick_story, i.pick_status, i.pick_extra, w.name AS category,
       (i.day + make_interval(hours => i.hour, mins => i.minute))::timestamp AS incident_at,
       s.purok, s.street, (1 + floor(i.pick_extra * 180)::int) AS house,
       (ARRAY[200,350,500,800,1000,1500,2000,2500,3000,5000,7500,10000,15000,20000])[1 + floor(i.pick_story * 14)::int] AS amount,
       (ARRAY['a mobile phone','a bicycle','a motorcycle helmet','a wallet with IDs','a gas tank (LPG)','laundry from a clothesline',
              'a water meter','electric wires','a cellphone charger and earphones','a pair of rubber shoes','a scrap metal pile','a tricycle side mirror'])[1 + floor(i.pick_extra * 12)::int] AS item,
       (ARRAY['a videoke machine','a speaker set during a birthday party','a group drinking session','motorcycle engine revving',
              'barking dogs','a karaoke session at a sari-sari store','firecrackers','a basketball game on the street'])[1 + floor(i.pick_story * 8)::int] AS noise_source
FROM seed_incidents i
JOIN seed_category_weights w ON i.pick_category >= w.low AND i.pick_category < w.high
CROSS JOIN LATERAL (SELECT purok, street FROM seed_streets ORDER BY random() + i.seq * 0 LIMIT 1) AS s;

-- Narratives: what desk officers actually write, varied per category; facts not yet verified are said so.
ALTER TABLE seed_records ADD COLUMN narrative text, ADD COLUMN location text, ADD COLUMN has_respondent boolean;
UPDATE seed_records SET
    location = CASE
        WHEN category = 'Theft / Robbery' AND pick_story >= 0.6 THEN 'Malanday Public Market' 
        WHEN category = 'Lost and Found' AND pick_story < 0.4 THEN 'Malanday Barangay Hall'
        WHEN category = 'Lost and Found' AND pick_story < 0.7 THEN 'Jeepney terminal, ' || street
        ELSE house || ' ' || street || ', Purok ' || purok END,
    has_respondent = category IN ('Fraud / Estafa', 'Boundary Dispute', 'Harassment', 'Physical Injury / Assault',
        'Domestic Dispute', 'Trespassing', 'Cyberbullying / Online Threats')
        OR (category = 'Disturbance of Peace / Noise' AND pick_extra < 0.6)
        OR (category = 'Vandalism / Property Damage' AND pick_extra < 0.4),
    narrative = CASE category
    WHEN 'Disturbance of Peace / Noise' THEN CASE WHEN pick_story < 0.5 THEN
        format('Complainant reported loud noise from %s at a neighbouring house on %s that went on for several hours until around %s. The complainant said they had asked the household to lower the volume but the noise resumed. Tanods responded and the respondent agreed to stop for the night. Complainant requested that the incident be recorded in case it happens again.',
            noise_source, street, to_char(incident_at, 'HH12:MI AM'))
        ELSE format('Residents of Purok %s complained about %s near %s %s. Responding tanods reminded those present of the barangay ordinance on quiet hours (10:00 PM to 5:00 AM). No injuries or damage were reported. The respondent was invited to the barangay hall for a dialogue.',
            purok, noise_source, house, street) END
    WHEN 'Fraud / Estafa' THEN CASE WHEN pick_story < 0.55 THEN
        format('Complainant states that the respondent borrowed PHP %s with a promise to pay within one month. Despite several reminders the amount remains unpaid. Complainant has screenshots of their chat messages as proof. Both parties are to be summoned for mediation before the Lupong Tagapamayapa.', to_char(amount, 'FM999,999'))
        ELSE format('Complainant reported paying PHP %s through GCash to an online seller for an item that was never delivered. The seller is reportedly a resident of Purok %s and has stopped replying. Complainant provided the transaction reference number; it has not yet been verified.', to_char(amount, 'FM999,999'), purok) END
    WHEN 'Theft / Robbery' THEN CASE WHEN pick_story < 0.6 THEN
        format('Complainant reported that %s was taken from outside their house at %s %s at around %s. No witness saw the person responsible. Complainant will check whether a neighbouring store''s CCTV covered the area. Value and description of the item are still to be confirmed.',
            item, house, street, to_char(incident_at, 'HH12:MI AM'))
        ELSE format('A vendor at the public market reported that %s went missing from their stall while they were attending to customers. A person of interest was described but not identified. Complainant was advised to report to the Marikina City Police Station if they wish to file a criminal complaint.', item) END
    WHEN 'Domestic Dispute' THEN CASE WHEN pick_story < 0.6 THEN
        format('Complainant reported a heated argument with a household member over household expenses on %s. No physical injury was reported. Both parties agreed to come to the barangay hall for counselling. Complainant was informed of the services of the barangay VAW desk.', street)
        ELSE format('Relatives living in the same compound on %s quarrelled over the use of a shared kitchen and water connection. The parties were advised to settle the matter through mediation. No threats or violence were reported.', street) END
    WHEN 'Harassment' THEN CASE WHEN pick_story < 0.5 THEN
        format('Complainant reported that the respondent repeatedly shouted insults at them whenever they passed along %s. The incidents reportedly started about two weeks ago. Complainant named two neighbours as witnesses, who have not yet given statements.', street)
        ELSE 'Complainant, a student, reported being catcalled and followed by a group of young men near the waiting shed. One respondent was identified by name. The parents of the minors involved will be invited to the barangay hall.' END
    WHEN 'Physical Injury / Assault' THEN CASE WHEN pick_story < 0.55 THEN
        format('A fistfight broke out during a drinking session at %s %s. The complainant sustained a cut on the lip and bruises and was brought to the health center. Tanods pacified both parties. The complainant was advised to secure a medico-legal certificate.', house, street)
        ELSE format('Complainant reported being pushed by a neighbour during an argument about a parked tricycle on %s. Complainant reported pain in the arm but no visible injury. The respondent denies pushing the complainant. Both parties are scheduled for a hearing.', street) END
    WHEN 'Lost and Found' THEN CASE WHEN pick_story < 0.6 THEN
        format('A resident turned in %s found along %s. The item was logged and kept by the desk officer for safekeeping. The owner may claim it upon presenting proof of ownership.', item, street)
        ELSE format('Complainant reported losing %s, possibly while riding a jeepney to the market. The item was not found in the barangay''s lost-and-found log at the time of reporting. Complainant left their name for follow-up.', item) END
    WHEN 'Vandalism / Property Damage' THEN
        format('Complainant reported that %s at %s %s was damaged overnight. %s Photographs were taken for documentation. The person responsible has not been identified.',
            (ARRAY['the gate','a parked motorcycle''s seat','a wall that was spray-painted','a potted plant display','a water hose and faucet','the windshield of a parked car'])[1 + floor(pick_story * 6)::int],
            house, street, CASE WHEN pick_extra < 0.4 THEN 'The complainant suspects a neighbour following an earlier dispute.' ELSE 'No witness came forward.' END)
    WHEN 'Boundary Dispute' THEN
        format('Neighbours on %s disagree on the position of a dividing fence and a drainage canal between their lots. The complainant claims the respondent''s extension encroaches by about %s centimetres. Both parties were asked to bring their land titles or tax declarations to the mediation hearing.', street, 20 + floor(pick_extra * 80)::int)
    WHEN 'Cyberbullying / Online Threats' THEN
        'Complainant reported that the respondent posted insulting remarks about them in a community Facebook group and sent threatening messages through Messenger. Screenshots were presented to the desk officer. Complainant was advised about filing with the PNP Anti-Cybercrime Group if the threats continue.'
    WHEN 'Trespassing' THEN
        format('Complainant reported that an unknown person entered their yard at %s %s at around %s and left when a dog started barking. Nothing was reported missing. Tanods conducted a roving patrol in the area.', house, street, to_char(incident_at, 'HH12:MI AM'))
    ELSE (ARRAY[
        format('Complainant asked for assistance about stray dogs on %s that chased children going to school. The matter was referred to the city veterinary office.', street),
        format('Report of a clogged drainage canal on %s causing flooding during heavy rain. Referred to the barangay maintenance team.', street),
        format('Request to record that a resident of Purok %s has been missing since the previous night; the resident later returned home and the family withdrew the request.', purok),
        format('Complaint about an illegally parked delivery truck blocking %s for several hours. The driver moved the truck after being asked by tanods.', street)])[1 + floor(pick_story * 4)::int]
    END;

-- Status: older cases are mostly settled; recent cases are still open.
INSERT INTO public."BlotterRecords"
    ("TrackingNumber", "CategoryId", "DeskOfficerId", "IncidentDate", "ReportedDate", "Location", "Narrative",
     "Status", "ResolutionDate", "ComplainantId", "RespondentId")
SELECT
    'BS-' || to_char(r.incident_at, 'YYYYMMDD') || '-' || upper(substr(md5('malanday' || r.seq), 1, 5)),
    c."CategoryId",
    (SELECT o."OfficerId" FROM public."Officers" o
      WHERE o."Role" = 'Officer' AND (o."ActiveStatus" OR r.day < date '2026-06-01')
      ORDER BY md5(o."Username" || r.seq) LIMIT 1),
    r.incident_at,
    r.incident_at + make_interval(mins => 20 + floor(r.pick_extra * r.pick_extra * 2880)::int),
    r.location, r.narrative,
    st.status,
    CASE WHEN st.status IN ('Resolved', 'Dismissed') THEN r.incident_at + make_interval(days => 1 + floor(r.pick_story * 25)::int) END,
    CASE WHEN r.category = 'Lost and Found' AND r.pick_story < 0.6 THEN NULL ELSE 1 + (abs(hashtext('c' || r.seq)) % 900) END,
    CASE WHEN r.has_respondent THEN 1 + (abs(hashtext('r' || r.seq)) % 900) END
FROM seed_records r
JOIN public."Categories" c ON c."Name" = r.category
CROSS JOIN LATERAL (SELECT CASE
    WHEN date '2026-12-05' - r.day <= 14 THEN CASE WHEN r.pick_status < 0.55 THEN 'Pending' WHEN r.pick_status < 0.9 THEN 'Ongoing' ELSE 'Resolved' END
    WHEN date '2026-12-05' - r.day <= 60 THEN CASE WHEN r.pick_status < 0.2 THEN 'Pending' WHEN r.pick_status < 0.5 THEN 'Ongoing' WHEN r.pick_status < 0.9 THEN 'Resolved' ELSE 'Dismissed' END
    ELSE CASE WHEN r.pick_status < 0.03 THEN 'Pending' WHEN r.pick_status < 0.09 THEN 'Ongoing' WHEN r.pick_status < 0.80 THEN 'Resolved' ELSE 'Dismissed' END
    END AS status) AS st
ORDER BY r.seq;

-- Complainant and respondent are never the same person.
UPDATE public."BlotterRecords" SET "RespondentId" = 1 + ("RespondentId" % 900) WHERE "RespondentId" = "ComplainantId";

-- Map points inside the barangay (about 14.645–14.660 N, 121.088–121.102 E), one cluster per purok.
INSERT INTO blottersync_private."SpatialCoordinates" ("RecordId", "Point")
SELECT b."RecordId",
       ST_SetSRID(ST_MakePoint(121.088 + ((p.purok - 1) % 4) * 0.0035 + (abs(hashtext('x' || b."RecordId")) % 1000) / 1000.0 * 0.003,
                               14.646 + ((p.purok - 1) / 4) * 0.006 + (abs(hashtext('y' || b."RecordId")) % 1000) / 1000.0 * 0.005), 4326)
FROM public."BlotterRecords" b
CROSS JOIN LATERAL (SELECT coalesce(substring(b."Location" from 'Purok (\d)')::int, 1) AS purok) AS p
WHERE abs(hashtext('map' || b."RecordId")) % 10 < 7;

INSERT INTO public."Announcements" ("Message", "DatePosted", "PostedByOfficerId", "IsActive", "Stage", "Severity", "ExpiresAtUtc")
SELECT a.message, a.posted, (SELECT "OfficerId" FROM public."Officers" WHERE "Username" = a.author), a.active, a.stage, a.severity, a.expires
FROM (VALUES
    ('Barangay clean-up drive this Saturday, 6:00 AM, starting at the riverbanks. Bring gloves and sacks.', timestamp '2025-01-08 08:00', 'rdelapaz', false, 'Published', 'Info', timestamp '2025-01-12 00:00'),
    ('Reminder: curfew for minors from 10:00 PM to 4:00 AM under the city ordinance. Parents will be called to the barangay hall.', timestamp '2025-03-01 09:00', 'evillanueva', false, 'Published', 'Info', timestamp '2025-06-01 00:00'),
    ('Dengue cases are rising in Purok 5 and 6. Clean water containers every week and join the 4 o''clock habit.', timestamp '2025-07-15 10:00', 'rdelapaz', false, 'Published', 'Warning', timestamp '2025-09-30 00:00'),
    ('Marikina River at second alarm. Residents of Purok 5 along the riverbanks, prepare to evacuate to Malanday Elementary School.', timestamp '2025-07-23 14:30', 'evillanueva', false, 'Published', 'Critical', timestamp '2025-07-25 00:00'),
    ('Forced evacuation lifted. Residents may return home; report damaged houses to the barangay hall.', timestamp '2025-07-25 07:00', 'evillanueva', false, 'Published', 'Info', timestamp '2025-08-01 00:00'),
    ('Free anti-rabies vaccination for dogs and cats at the barangay covered court on Sunday, 8:00 AM to 12:00 NN.', timestamp '2025-09-02 09:00', 'rdelapaz', false, 'Published', 'Info', timestamp '2025-09-08 00:00'),
    ('Ban on firecrackers and loud videoke after 10:00 PM during the holidays. Violations will be recorded in the blotter.', timestamp '2025-12-10 09:00', 'evillanueva', false, 'Published', 'Warning', timestamp '2026-01-02 00:00'),
    ('Lupong Tagapamayapa hearings move to Tuesdays and Thursdays, 1:00 PM, at the session hall.', timestamp '2026-02-03 08:30', 'rdelapaz', false, 'Published', 'Info', timestamp '2026-04-30 00:00'),
    ('Water service interruption in Purok 2 and 3 on Wednesday from 9:00 AM to 5:00 PM for pipe repairs.', timestamp '2026-04-14 16:00', 'rdelapaz', false, 'Published', 'Warning', timestamp '2026-04-16 00:00'),
    ('Heat index expected to reach 42°C this week. Avoid outdoor activity from 10:00 AM to 4:00 PM.', timestamp '2026-05-06 07:00', 'evillanueva', false, 'Published', 'Warning', timestamp '2026-05-12 00:00'),
    ('Beware of online sellers asking for advance GCash payment. Several residents have reported non-delivery this month.', timestamp '2026-08-20 10:00', 'evillanueva', true, 'Published', 'Warning', timestamp '2027-02-28 00:00'),
    ('Typhoon signal no. 2 raised over Metro Manila. Secure loose roofing and keep emergency bags ready.', timestamp '2026-09-18 05:30', 'evillanueva', false, 'Published', 'Critical', timestamp '2026-09-20 00:00'),
    ('Barangay hall office hours: Monday to Friday, 8:00 AM to 5:00 PM. The blotter desk is open 24 hours.', timestamp '2026-10-01 08:00', 'rdelapaz', true, 'Published', 'Info', NULL),
    ('Christmas season reminder: lock gates and do not leave LPG tanks, bicycles or laundry outside overnight.', timestamp '2026-11-28 18:00', 'evillanueva', true, 'Published', 'Warning', timestamp '2027-01-06 00:00'),
    ('Simbang Gabi traffic plan: M.H. del Pilar St. closed to vehicles from 3:30 AM to 6:00 AM, December 16 to 24.', timestamp '2026-12-03 09:00', 'evillanueva', true, 'Reviewed', 'Info', timestamp '2026-12-25 00:00'),
    ('Draft: holiday firecracker ban and designated community fireworks area at the covered court.', timestamp '2026-12-04 15:00', 'evillanueva', false, 'Draft', 'Warning', timestamp '2027-01-02 00:00'),
    ('Free legal aid consultation with the Public Attorney''s Office at the barangay hall on December 12, 9:00 AM.', timestamp '2026-12-02 10:00', 'rdelapaz', true, 'Published', 'Info', timestamp '2026-12-13 00:00'),
    ('Barangay assembly on Saturday, 2:00 PM, at the covered court. Agenda: drainage project and peace-and-order report.', timestamp '2026-11-20 09:00', 'rdelapaz', false, 'Published', 'Info', timestamp '2026-11-29 00:00')
) AS a(message, posted, author, active, stage, severity, expires);

COMMIT;
ANALYZE public."Officers", public."Residents", public."BlotterRecords", public."Announcements";

SELECT 'Staff accounts' AS item, count(*) FROM public."Officers"
UNION ALL SELECT 'Residents', count(*) FROM public."Residents"
UNION ALL SELECT 'Blotter entries', count(*) FROM public."BlotterRecords"
UNION ALL SELECT '  pending', count(*) FROM public."BlotterRecords" WHERE "Status" = 'Pending'
UNION ALL SELECT '  ongoing', count(*) FROM public."BlotterRecords" WHERE "Status" = 'Ongoing'
UNION ALL SELECT 'Map points', count(*) FROM blottersync_private."SpatialCoordinates"
UNION ALL SELECT 'Advisories', count(*) FROM public."Announcements";
