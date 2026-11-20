import math
import unittest

from meta_schema import (
    SCHEMA_VERSION,
    adapt_decision,
    constraint_family,
    validate_decision,
)


def acatime_record() -> dict:
    return {
        "run_id": "prod-L1",
        "snapshot_id": "prod-L1-00001-P0",
        "iteration": 42,
        "continue_gain": 50,
        "continue_recovery_gain": 70,
        "continue_recovery_best_gain": 70,
        "continue_time_ms": 4000,
        "state": {
            "score": 160000,
            "best_score": 160000,
            "base_score": 152440,
            "stagnation": 12,
            "elapsed_ms": 24000,
            "remaining_ms": 36000,
            "cheap_engine_available": True,
            "portfolio": "itc",
            "adaptive_portfolio": True,
            "instance": {
                "group_subjects": 830,
                "slots": 7485,
                "series": 936,
                "teachers": 153,
                "student_groups": 42,
                "classrooms": 0,
                "days": 98,
                "max_lessons_per_day": 4,
            },
            "population": [{"index": 0, "score": 160000, "lineage": 0}],
            "top_series": [
                {
                    "series_key": "6446:57",
                    "heat": 2000,
                    "domain_size": 4,
                    "conflict_degree": 2,
                    "structural_score": 184,
                    "is_low_days_danger": False,
                    "date": "2025-09-02T00:00:00+03:00",
                    "pair": 4,
                }
            ],
            "hotspots": [
                {
                    "source": "cheap_eval",
                    "rule_id": 107,
                    "rule_name": "Штраф за більше 3 пар в день",
                    "weight": 2000,
                    "rule_value": -2000,
                    "rule_baseline": 0,
                    "rule_delta": -2000,
                    "unit": 464,
                    "series_count": 4,
                    "series_keys": ["6871:524", "6899:554"],
                    "teacher_ids": [1452, 1409],
                    "group_ids": [463, 464],
                    "date": "2025-10-31T00:00:00+02:00",
                    "pair": 2,
                }
            ],
            "recent_ops": [
                {
                    "operation_name": "itc_class_mutation",
                    "reward": 0,
                    "accepted": False,
                    "milliseconds": 10,
                }
            ],
        },
        "candidates": [
            {
                "candidate": {
                    "candidate_id": "prod-L1-00001-P0-C0",
                    "source": "rule_hotspot",
                    "strategy": "targeted_lns",
                    "series_ids": [1, 2],
                    "series_keys": ["6871:524", "6899:554"],
                    "features": {
                        "series_count": 2,
                        "domain_mean": 4.2,
                        "domain_min": 2,
                        "heat_mean": 1800,
                        "conflict_mean": 3.1,
                        "structural_mean": 180,
                        "low_days_count": 0,
                        "teacher_count": 2,
                        "group_count": 2,
                        "rule_weight_max": 2000,
                        "rule_delta_sum": -4000,
                    },
                },
                "gain": 100,
                "recovery_gain": 300,
                "recovery_best_gain": 300,
                "time_ms": 2000,
                "recovery_time_ms": 2000,
                "accepted": True,
                "recovered": True,
                "unassigned": 0,
                "changed_count": 3,
            },
            {
                "candidate": {
                    "candidate_id": "prod-L1-00001-P0-C1",
                    "source": "rule_hotspot_eject",
                    "strategy": "ejection_chain",
                    "series_ids": [3],
                    "series_keys": ["6903:559"],
                    "features": {
                        "series_count": 1,
                        "domain_mean": 3.0,
                        "domain_min": 3,
                        "heat_mean": 2000,
                        "conflict_mean": 1.0,
                        "structural_mean": 185,
                        "low_days_count": 0,
                        "teacher_count": 1,
                        "group_count": 1,
                        "rule_weight_max": 2000,
                        "rule_delta_sum": -2000,
                    },
                },
                "gain": 0,
                "recovery_gain": 500,
                "recovery_best_gain": 500,
                "time_ms": 50,
                "recovery_time_ms": 2000,
                "accepted": True,
                "recovered": True,
                "unassigned": 0,
                "changed_count": 1,
            },
        ],
    }


def itc_record() -> dict:
    return {
        "run_id": "tg-spr18-L1",
        "snapshot_id": "tg-spr18-L1-00001-P0",
        "iteration": 21,
        "continue_gain": 40,
        "continue_recovery_gain": 40,
        "continue_recovery_best_gain": 40,
        "continue_time_ms": 4000,
        "state": {
            "score": 981660,
            "best_score": 981660,
            "base_score": 979872,
            "stagnation": 4,
            "elapsed_ms": 20000,
            "remaining_ms": 40000,
            "cheap_engine_available": True,
            "portfolio": "itc",
            "adaptive_portfolio": True,
            "instance": {
                "group_subjects": 676,
                "slots": 1036,
                "series": 1036,
                "teachers": 676,
                "student_groups": 760,
                "classrooms": 24,
                "days": 112,
                "max_lessons_per_day": 10,
            },
            "population": [{"index": 0, "score": 981660, "lineage": 0}],
            "top_series": [
                {
                    "series_key": "21:91",
                    "heat": 0,
                    "domain_size": 7,
                    "conflict_degree": 0,
                    "structural_score": 238,
                    "is_low_days_danger": True,
                    "date": "2025-09-16T00:00:00",
                    "pair": 7,
                }
            ],
            "hotspots": [
                {
                    "source": "structural",
                    "rule_id": 0,
                    "weight": 244,
                    "rule_value": 0,
                    "rule_baseline": 0,
                    "rule_delta": 0,
                    "unit": 0,
                    "series_count": 1,
                    "series_keys": ["21:91"],
                    "teacher_ids": [900021],
                    "group_ids": [2000021, 3000002],
                    "date": "2025-09-16T00:00:00",
                    "pair": 7,
                }
            ],
            "recent_ops": [],
        },
        "candidates": [
            {
                "candidate": {
                    "candidate_id": "tg-spr18-L1-00001-P0-C0",
                    "source": "random_eject",
                    "strategy": "ejection_chain",
                    "series_ids": [91],
                    "series_keys": ["21:91"],
                    "features": {
                        "series_count": 1,
                        "domain_mean": 7,
                        "domain_min": 7,
                        "heat_mean": 0,
                        "conflict_mean": 0,
                        "structural_mean": 238,
                        "low_days_count": 1,
                        "teacher_count": 1,
                        "group_count": 2,
                        "rule_weight_max": 0,
                        "rule_delta_sum": 0,
                    },
                },
                "gain": 0,
                "recovery_gain": 0,
                "recovery_best_gain": 0,
                "time_ms": 10,
                "recovery_time_ms": 2000,
                "accepted": True,
                "recovered": True,
                "unassigned": 0,
                "changed_count": 1,
            }
        ],
    }


class MetaSchemaTests(unittest.TestCase):
    def test_acatime_adapter(self):
        decision = adapt_decision(acatime_record(), "acatime")
        self.assertEqual(decision["schema_version"], SCHEMA_VERSION)
        self.assertEqual(decision["domain"], "acatime")
        self.assertEqual(validate_decision(decision), [])
        self.assertEqual(decision["actions"][0]["action_type"], "continue")
        self.assertEqual(
            [action["action_type"] for action in decision["actions"]],
            ["continue", "targeted_lns", "ejection_chain"],
        )
        self.assertFalse(decision["action_availability"]["room_repair"])
        self.assertEqual(decision["constraints"][0]["family"], "time")
        self.assertEqual(decision["constraints"][0]["scope"], "teacher")
        self.assertTrue(math.isfinite(decision["state"]["score_ratio"]))
        self.assertTrue(
            all(
                math.isfinite(action["outcome"]["delta_norm"])
                for action in decision["actions"][1:]
            )
        )

    def test_itc_adapter(self):
        decision = adapt_decision(itc_record(), "itc")
        self.assertEqual(decision["domain"], "itc")
        self.assertEqual(validate_decision(decision), [])
        self.assertTrue(decision["action_availability"]["room_repair"])
        self.assertEqual(decision["constraints"][0]["family"], "structure")
        self.assertEqual(decision["actions"][1]["action_type"], "ejection_chain")
        self.assertEqual(decision["actions"][1]["targets"], ["21:91"])

    def test_constraint_family_mapping(self):
        self.assertEqual(constraint_family("Штраф за вікна між парами", 108), "time")
        self.assertEqual(constraint_family("Room capacity", 7), "room")
        self.assertEqual(constraint_family("Teacher workload", 8), "teacher")
        self.assertEqual(constraint_family("Student group gap", 9), "student")
        self.assertEqual(constraint_family("itc-official-cost", 1), "objective")
        self.assertEqual(constraint_family(None, 0, "structural"), "structure")

    def test_missing_hotspots(self):
        record = acatime_record()
        record["state"]["hotspots"] = []
        decision = adapt_decision(record, "acatime")
        self.assertEqual(decision["constraints"], [])
        self.assertEqual(validate_decision(decision), [])

    def test_continue_only(self):
        record = acatime_record()
        record["candidates"] = []
        decision = adapt_decision(record, "acatime")
        self.assertEqual(len(decision["actions"]), 1)
        self.assertEqual(validate_decision(decision), [])

    def test_conflict_topology_features_mapped(self):
        record = acatime_record()
        record["state"]["top_series"][0]["free_domain_count"] = 1
        record["state"]["top_series"][0]["single_blocker_domain_count"] = 2
        record["state"]["top_series"][0]["ejectable_domain_count"] = 2
        record["state"]["top_series"][0]["multi_blocker_domain_count"] = 1
        record["state"]["top_series"][0]["same_day_peer_count"] = 3
        record["state"]["top_series"][0]["single_blocker_series_keys"] = ["6871:524"]
        record["state"]["hotspots"][0]["series_free_domain_mean"] = 0.5
        record["state"]["hotspots"][0]["series_ejectable_domain_mean"] = 1.5
        record["state"]["hotspots"][0]["series_locked_count"] = 2
        record["candidates"][0]["candidate"]["features"]["free_domain_mean"] = 0.5
        record["candidates"][0]["candidate"]["features"]["ejectable_domain_sum"] = 3
        record["candidates"][0]["candidate"]["features"]["unlocked_domain_count"] = 2
        record["candidates"][0]["candidate"]["features"]["external_blocker_count"] = 1

        decision = adapt_decision(record, "acatime")
        self.assertEqual(validate_decision(decision), [])
        ent = decision["entities"][0]["features"]
        self.assertEqual(ent["free_domain_count"], 1.0)
        self.assertEqual(ent["ejectable_domain_count"], 2.0)
        self.assertEqual(ent["same_day_peer_count"], 3.0)
        self.assertEqual(
            decision["entities"][0]["metadata"]["single_blocker_series_keys"],
            ["6871:524"],
        )
        con = decision["constraints"][0]
        self.assertEqual(con["free_domain_mean"], 0.5)
        self.assertEqual(con["ejectable_domain_mean"], 1.5)
        self.assertEqual(con["locked_count"], 2)
        act_feat = decision["actions"][1]["features"]
        self.assertEqual(act_feat["ejectable_domain_sum"], 3.0)
        self.assertEqual(act_feat["unlocked_domain_count"], 2.0)
        self.assertEqual(act_feat["external_blocker_count"], 1.0)


if __name__ == "__main__":
    unittest.main()
