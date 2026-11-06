# ITC 2019 reduced instances

The XML files here are the **competition-reduced** datasets from DTU, i.e. the
same instances that were used during ITC 2019 (and by the UniTime reference
runs), with redundant data removed. They are not the post-competition
reductions.

| file | classes | rooms | source | MD5 |
|---|---:|---:|---|---|
| `tg-fal17_reduced.xml` | 711 | 23 (XML records) | DTU 10.11583/DTU.20014127 | `b91606c6168c60a2556b6f476bdf1ed9` |
| `iku-fal17_reduced.xml` | 2,641 | 214 | DTU 10.11583/DTU.20014127 | `a91541757cedc71f29013855e9fe98d1` |
| `lums-fal17_reduced.xml` | 502 | 97 | DTU 10.11583/DTU.20014127 | `1d6bcfc56258ea63d4c792bfaf0df916` |
| `lums-spr18_reduced.xml` | 487 | 73 | DTU 10.11583/DTU.20014127 | `927d448c2502c38443e6e94c9e7e3f47` |

Dataset page: <https://doi.org/10.11583/DTU.20014127>
(the competition-reduced datasets; the paper's "reduced instances").

Direct files:

- `https://ndownloader.figshare.com/files/35662994` — `tg-fal17_reduced.xml`
- `https://ndownloader.figshare.com/files/35662964` — `iku-fal17_reduced.xml`
- `https://ndownloader.figshare.com/files/35663195` — `lums-fal17_reduced.xml`
- `https://ndownloader.figshare.com/files/35663075` — `lums-spr18_reduced.xml`

## Do not mix with the post-competition reduction

There is a second DTU release, *ITC 2019 post-competition reduced datasets*
(DOI `10.11583/DTU.20014070`), e.g. `iku-fal17_postcompetition2.xml`. It is
further reduced after the competition and is **not** the version used for the
published competition/UniTime comparisons. For `iku-fal17` the difference is
visible:

| dataset | candidate times | soft pairs | hard pairs |
|---|---:|---:|---:|
| competition-reduced (used here) | 84,100 | 1,070 | 23,229 |
| post-competition reduced | 81,637 | 638 | 23,229 |

The hard structure is unchanged, but the soft objective/search space is not
identical, so use the competition-reduced files for any comparison with
published scores.
