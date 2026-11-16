# 11 — FILES vs FILES1 (hash-level; row-level only for configuration tables)
- identical: 54
- different: 30
- only in FILES: 0
- only in FILES1: 0

## Different files
- CIMENTO.DBF: 751 vs 751 bytes
- CURPROD.DBF: 2344 vs 2984 bytes
- HARRAP.DBF: 1485 vs 4422 bytes
- HARSET.DBF: 566 vs 566 bytes
- HRANGE.DBF: 813 vs 813 bytes
- INOUT1.DBF: 6627 vs 6627 bytes
- INOUT2.DBF: 4647 vs 4647 bytes
- IRSALIYE.DBF: 2978 vs 4243 bytes
- LANG.DBF: 382 vs 382 bytes
- MAKRO.DBF: 1545 vs 1289 bytes
- MANSET.DBF: 429 vs 429 bytes
- MANUEL.DBF: 774217 vs 1905 bytes
- NEM.DBF: 780 vs 780 bytes
- NRARIZA.DBF: 577 vs 360 bytes
- OLAY.DBF: 5547655 vs 1566566 bytes
- PARECORD.DBF: 18477 vs 18477 bytes
- PERFORM.DBF: 607 vs 607 bytes
- PROD.DBF: 1190 vs 1190 bytes
- RARIZA.DBF: 360 vs 360 bytes
- RECISET.DBF: 482 vs 482 bytes
- RECIST.DBF: 1846 vs 7096 bytes
- SEVKIZLE.DBF: 7154612 vs 29563 bytes
- SEVKRAP.DBF: 1215 vs 1434 bytes
- SEVKSET.DBF: 742 vs 742 bytes
- SILO.DBF: 1385 vs 1385 bytes
- STOKRAP.DBF: 1372 vs 1099 bytes
- STOKRAPT.DBF: 471 vs 445 bytes
- STOKSET.DBF: 525 vs 525 bytes
- TESIS.DBF: 4043 vs 4043 bytes
- USRIGHT.DBF: 23172 vs 19337 bytes

## Only in FILES

## Only in FILES1

## Config tables row-level differences
- SYSBIT: 426 vs 426 rows, 0 differing rows
- SYSREG: 517 vs 517 rows, 0 differing rows
- PARECORD: 190 vs 190 rows, 58 differing rows
    - rec 1: {'DEGER': (20, 0)}
    - rec 2: {'DEGER': (20, 0)}
    - rec 3: {'DEGER': (2, 0)}
    - rec 4: {'DEGER': (2, 0)}
    - rec 13: {'DEGER': (2, 1)}
    - rec 15: {'DEGER': (2, 1)}
    - rec 16: {'DEGER': (2, 1)}
    - rec 17: {'DEGER': (2, 1)}
    - rec 21: {'DEGER': (1, 0)}
    - rec 22: {'DEGER': (1, 0)}
    - rec 23: {'DEGER': (1, 0)}
    - rec 24: {'DEGER': (1, 0)}
    - rec 29: {'DEGER': (12, 15)}
    - rec 32: {'DEGER': (0, 20)}
    - rec 33: {'DEGER': (12, 10)}
    - rec 34: {'DEGER': (12, 2)}
    - rec 60: {'DEGER': (3, 5)}
    - rec 65: {'DEGER': (0, 2)}
    - rec 66: {'DEGER': (0, 2)}
    - rec 67: {'DEGER': (0, 2)}
- INOUT: 156 vs 156 rows, 0 differing rows
- PDT: 54 vs 54 rows, 0 differing rows
- PLCCOM: 2 vs 2 rows, 0 differing rows
